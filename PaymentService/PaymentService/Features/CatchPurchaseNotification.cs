using Microsoft.EntityFrameworkCore;
using PaymentService.Abstractions;
using PaymentService.DbContexts;
using PaymentService.Models.YandexKassa;
using PaymentService.Providers.YooKassa;
using PaymentService.Services;
using Status = PaymentService.Models.ValueObjects.PaymentSessionStatus;

namespace PaymentService.Features;

public class CatchPurchaseNotification
{
    public sealed class Endpoint : IEndpoint
    {
        public void MapEndpoint(IEndpointRouteBuilder app)
        {
            app.MapPost("api/Payments/notification", Handler);
        }
    }

    internal static async Task<IResult> Handler(
        CatchNotificationRequest request,
        AppDbContext db,
        PaymentProcessor processor,
        ILogger<CatchPurchaseNotification> logger,
        CancellationToken ct)
    {
        if (request.Type != "notification" || request.Event is not ("payment.succeeded" or "payment.canceled"))
            return Results.Ok();

        var id = request.Object?.Id;

        if (string.IsNullOrWhiteSpace(id) || id.Length > 100)
            return Results.BadRequest();

        var session = await db.PaymentSessions.AsNoTracking()
            .SingleOrDefaultAsync(p => p.YooKassaPaymentId == id, ct);

        if (session is null)
        {
            logger.LogWarning("Нет сессии для платежа {Id}", id);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        if (session.Status is Status.Completed or Status.Failed or Status.RequiresReview)
            return Results.Ok();

        var expected = request.Event == "payment.succeeded"
            ? YooKassaPaymentStatus.Succeeded
            : YooKassaPaymentStatus.Canceled;

        try
        {
            var result = await processor.VerifyAsync(session, ct, expected);
            
            if (result.IsFailure)
            {
                logger.LogError("Не удалось проверить платёж {Id}. {Code}: {Message}",
                    id, result.Error.Code, result.Error.Message);
                
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            return result.Value == Status.Pending
                ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable)
                : Results.Ok();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Ошибка обработки платежа {Id}", id);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }
}
