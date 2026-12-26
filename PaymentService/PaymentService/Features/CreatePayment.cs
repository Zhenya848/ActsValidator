using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PaymentService.Abstractions;
using PaymentService.DbContexts;
using PaymentService.Extensions;
using PaymentService.Models;
using PaymentService.Models.Shared;
using PaymentService.Models.Shared.ValueObjects.Id;
using PaymentService.Models.ValueObjects;
using PaymentService.Options;
using PaymentService.Services;

namespace PaymentService.Features;

public class CreatePayment
{
    internal sealed record CreatePaymentRequest(string ProductId);

    public sealed class Endpoint : IEndpoint
    {
        public void MapEndpoint(IEndpointRouteBuilder app)
        {
            app.MapPost("api/Payments/create", Handler);
        }
    }

    internal static async Task<IResult> Handler(
        CreatePaymentRequest request,
        ClaimsPrincipal user,
        AppDbContext db,
        PaymentProcessor processor,
        IOptions<YandexKassaOptions> options,
        ILogger<CreatePayment> logger,
        CancellationToken ct)
    {
        if (user.Identity?.IsAuthenticated != true || user.GetUserId() is not Guid userId)
            return Results.Unauthorized();

        var email = user.GetUserEmail();

        if (string.IsNullOrWhiteSpace(email) ||
            !bool.TryParse(user.GetUserEmailVerified(), out var verified) || !verified)
            return Errors.User.NotVerified().ToIResultResponse();

        if (string.IsNullOrWhiteSpace(request.ProductId))
            return Errors.General.ValueIsRequired("productId").ToIResultResponse();

        var product = await db.Products.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == request.ProductId && p.IsActive, ct);

        if (product is null)
            return Error.NotFound("product.not.found", "Тариф не найден").ToIResultResponse();

        var result = PaymentSession.Create(PaymentSessionId.AddNewId(), userId, email,
            product.Id, DateTime.UtcNow, product.Price, options.Value.ShopId, options.Value.IsTest);

        if (result.IsFailure)
            return result.Error.ToIResultResponse();

        var session = result.Value;

        db.PaymentSessions.Add(session);
        await db.SaveChangesAsync(ct);

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var creation = await processor.CreateAsync(session, timeout.Token);
            
            if (creation.IsFailure)
            {
                logger.LogError("Не удалось создать платёж для сессии {SessionId}. {Code}: {Message}",
                    session.Id.Value, creation.Error.Code, creation.Error.Message);
                
                return creation.Error.ToIResultResponse();
            }

            if (!string.IsNullOrWhiteSpace(creation.Value.Url))
                return Results.Ok(Envelope.Ok(creation.Value.Url));

            if (creation.Value.Status == PaymentSessionStatus.Failed)
                return Error.Conflict("payment.canceled", "Платёж отменён").ToIResultResponse();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Не удалось создать или привязать платёж {SessionId}", session.Id.Value);
        }

        return Error.Failure("payment.status.unknown",
            "Не удалось подтвердить создание платежа. Не повторяйте оплату сразу.").ToIResultResponse();
    }
}
