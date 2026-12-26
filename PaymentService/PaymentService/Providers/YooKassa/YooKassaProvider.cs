using System.Net;
using CSharpFunctionalExtensions;
using PaymentService.Models.Shared;
using YK = Yandex.Checkout.V3;

namespace PaymentService.Providers.YooKassa;

public sealed class YooKassaProvider(YK.AsyncClient client, ILogger<YooKassaProvider> logger) : IYooKassaProvider
{
    public Task<Result<YooKassaPayment, Error>> CreatePaymentAsync(
        Guid sessionId, decimal amount, string currency, string returnUrl, CancellationToken ct)
    {
        var key = sessionId.ToString("D");
        var request = new YK.NewPayment
        {
            Amount = new YK.Amount { Value = amount, Currency = currency },
            Capture = true,
            Confirmation = new YK.Confirmation { Type = YK.ConfirmationType.Redirect, ReturnUrl = returnUrl },
            Metadata = new() { ["paymentSessionId"] = key }
        };

        return SendAsync(() => client.CreatePaymentAsync(request, key, ct));
    }

    public Task<Result<YooKassaPayment, Error>> GetPaymentAsync(string paymentId, CancellationToken ct) =>
        SendAsync(() => client.GetPaymentAsync(paymentId, ct));

    private async Task<Result<YooKassaPayment, Error>> SendAsync(Func<Task<YK.Payment>> send)
    {
        YK.Payment payment;
        
        try
        {
            payment = await send();
        }
        catch (YK.YandexCheckoutException ex) when (ex.StatusCode == HttpStatusCode.BadRequest)
        {
            return Error.Validation("yookassa.invalid.request", "ЮKassa отклонила параметры запроса");
        }
        catch (YK.YandexCheckoutException ex)
        {
            logger.LogWarning("Ошибка API ЮKassa, HTTP {StatusCode}", (int)ex.StatusCode);
            return Error.Failure("yookassa.request.failed", "Не удалось получить подтверждение от ЮKassa");
        }

        if (payment is null || string.IsNullOrWhiteSpace(payment.Id) || payment.Id.Length > 100)
            return Error.Failure("yookassa.invalid.response", "ЮKassa не вернула корректный ID платежа");

        YooKassaPaymentStatus? status = payment.Status switch
        {
            YK.PaymentStatus.Pending => YooKassaPaymentStatus.Pending,
            YK.PaymentStatus.WaitingForCapture => YooKassaPaymentStatus.WaitingForCapture,
            YK.PaymentStatus.Succeeded => YooKassaPaymentStatus.Succeeded,
            YK.PaymentStatus.Canceled => YooKassaPaymentStatus.Canceled,
            _ => null
        };

        if (status is null)
            return Error.Failure("yookassa.unknown.status", "Неизвестный статус платежа ЮKassa");

        return new YooKassaPayment(
            payment.Id,
            status.Value,
            payment.Amount?.Value,
            payment.Amount?.Currency,
            payment.Recipient?.AccountId,
            payment.Metadata?.GetValueOrDefault("paymentSessionId"),
            payment.Test,
            payment.Paid,
            payment.RefundedAmount is { Value: > 0m },
            payment.Confirmation?.ConfirmationUrl);
    }
}
