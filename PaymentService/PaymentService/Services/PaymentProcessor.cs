using System.Globalization;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PaymentMessaging.Contracts.Messaging;
using PaymentService.DbContexts;
using PaymentService.Models;
using PaymentService.Models.Shared;
using PaymentService.Models.Shared.ValueObjects.Id;
using PaymentService.Options;
using PaymentService.Outbox;
using PaymentService.Providers.YooKassa;
using Status = PaymentService.Models.ValueObjects.PaymentSessionStatus;

namespace PaymentService.Services;

public sealed record PaymentCreationResult(Status Status, string? Url = null);

public sealed class PaymentProcessor(
    AppDbContext db,
    IYooKassaProvider provider,
    IOptions<YandexKassaOptions> options,
    ILogger<PaymentProcessor> logger)
{
    private const string ReturnUrl = "https://express-sverka.ru/";

    public async Task<Result<PaymentCreationResult, Error>> CreateAsync(PaymentSession session, CancellationToken ct)
    {
        if (session.Status != Status.Created || session.YooKassaPaymentId is not null)
            return Error.Conflict("payment.session.not.new", "Сессия уже использована для создания платежа");

        if (!MatchesShop(session))
            return Error.Conflict("payment.shop.mismatch", "Сессия не соответствует настройкам магазина");

        if (session.Amount is not decimal amount || string.IsNullOrWhiteSpace(session.Currency))
            return Error.Validation("payment.amount.missing", "В сессии отсутствует сумма или валюта");

        if (DateTime.UtcNow - session.CreatedAt >= TimeSpan.FromHours(23))
            return await ReviewCreationAsync(session, "Истёк срок повтора создания платежа", ct);

        var result = await provider.CreatePaymentAsync(session.Id.Value, amount, session.Currency, ReturnUrl, ct);
        
        if (result.IsFailure)
        {
            if (result.Error.ErrorType == ErrorType.Validation)
                return await ReviewCreationAsync(session, result.Error.Message, ct);

            return result.Error;
        }

        var payment = result.Value;
        var bindSessionResult = session.BindPayment(payment.Id);
        
        if (bindSessionResult.IsFailure)
            return bindSessionResult.Error;
        
        await db.SaveChangesAsync(ct);

        if (!MatchesOrder(session, payment))
            return await ReviewCreationAsync(session, "Данные созданного платежа не совпали с заказом", ct);

        if (payment.Status == YooKassaPaymentStatus.Pending)
        {
            if (!Uri.TryCreate(payment.ConfirmationUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
                return await ReviewCreationAsync(session, "Отсутствует ссылка на оплату", ct);

            return new PaymentCreationResult(Status.Pending, payment.ConfirmationUrl);
        }
        
        var verified = await VerifyAsync(session, ct);
        return verified.Map(status => new PaymentCreationResult(status, status == Status.Completed ? ReturnUrl : null));
    }

    public async Task<Result<Status, Error>> VerifyAsync(
        PaymentSession session, CancellationToken ct, YooKassaPaymentStatus? expected = null)
    {
        if (session.Status != Status.Pending || string.IsNullOrWhiteSpace(session.YooKassaPaymentId))
            return Error.Conflict("payment.session.not.pending", "Сессия не ожидает подтверждения платежа");

        if (!MatchesShop(session))
            return Error.Conflict("payment.shop.mismatch", "Сессия не соответствует настройкам магазина");

        var result = await provider.GetPaymentAsync(session.YooKassaPaymentId, ct);
        
        if (result.IsFailure)
            return result.Error;

        var payment = result.Value;
        
        if (!MatchesOrder(session, payment))
            return await ReviewAsync(session, "Данные платежа не совпали с заказом", ct);

        if (expected.HasValue && payment.Status != expected)
        {
            logger.LogWarning("Событие {Expected} расходится со статусом {Actual} для {Id}",
                expected, payment.Status, session.Id.Value);
            return Status.Pending;
        }

        if (payment.Status == YooKassaPaymentStatus.Canceled)
            return await TransitionAsync(session, Status.Failed, ct);

        if (payment.Status != YooKassaPaymentStatus.Succeeded)
            return Status.Pending;

        if (!payment.Paid || payment.HasRefund)
            return await ReviewAsync(session, "Оплата не подтверждена или уже был возврат", ct);

        return await TransitionAsync(session, Status.Completed, ct);
    }

    private bool MatchesShop(PaymentSession session) =>
        session.ShopId == options.Value.ShopId && session.IsTest == options.Value.IsTest;

    internal static bool MatchesOrder(PaymentSession session, YooKassaPayment payment) =>
        !string.IsNullOrWhiteSpace(payment.Id) && payment.Id == session.YooKassaPaymentId &&
        payment.Amount is > 0m && payment.Amount == session.Amount &&
        payment.Currency == "RUB" && payment.Currency == session.Currency &&
        payment.IsTest.HasValue && payment.IsTest == session.IsTest &&
        session.ShopId is int shopId && payment.AccountId == shopId.ToString(CultureInfo.InvariantCulture) &&
        payment.SessionId == session.Id.Value.ToString("D");

    private async Task<Result<PaymentCreationResult, Error>> ReviewCreationAsync(
        PaymentSession session, string reason, CancellationToken ct)
    {
        var review = await ReviewAsync(session, reason, ct);
        return review.Map(status => new PaymentCreationResult(status));
    }

    private Task<Result<Status, Error>> ReviewAsync(PaymentSession session, string reason, CancellationToken ct)
    {
        logger.LogError("Требуется проверка сессии {Id}. {Reason}", session.Id.Value, reason);
        return TransitionAsync(session, Status.RequiresReview, ct);
    }

    private async Task<Result<Status, Error>> TransitionAsync(PaymentSession session, Status target, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var row = db.PaymentSessions.Where(p => p.Id == session.Id);
        var changed = await row
            .Where(p => p.Status == session.Status && p.YooKassaPaymentId == session.YooKassaPaymentId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(p => p.Status, target)
                .SetProperty(p => p.NextCheckAt, (DateTime?)null), ct);

        if (changed == 0)
            return await row.Select(p => p.Status).SingleAsync(ct);

        if (target == Status.Completed)
        {
            var purchase = EnqueuePurchase(session);
            if (purchase.IsFailure)
                return purchase.Error;

            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        return target;
    }

    private UnitResult<Error> EnqueuePurchase(PaymentSession session)
    {
        var now = DateTime.UtcNow;
        if (session.IsTest == false)
        {
            var receipt = Receipt.Create(ReceiptId.Create(session.Id.Value), session.Amount!.Value,
                session.Currency!, session.UserEmail, now);
            if (receipt.IsFailure)
                return receipt.Error;

            db.Receipts.Add(receipt.Value);
        }

        var purchase = new ProductWasBoughtEvent(session.Id.Value, session.UserId, session.ProductId);
        db.OutboxMessages.Add(new OutboxMessage(
            OutboxMessageId.Create(session.Id.Value),
            typeof(ProductWasBoughtEvent).AssemblyQualifiedName!,
            JsonSerializer.Serialize(purchase), now));

        return Result.Success<Error>();
    }
}
