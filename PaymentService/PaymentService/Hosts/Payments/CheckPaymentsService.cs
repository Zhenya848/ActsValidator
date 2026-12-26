using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PaymentService.DbContexts;
using PaymentService.Models.ValueObjects;
using PaymentService.Options;
using PaymentService.Services;

namespace PaymentService.Hosts.Payments;

public sealed class CheckPaymentsService(
    AppDbContext db,
    PaymentProcessor processor,
    IOptions<YandexKassaOptions> options,
    ILogger<CheckPaymentsService> logger)
{
    public async Task Execute(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var due = db.PaymentSessions.Where(p => p.NextCheckAt <= now &&
            p.ShopId == options.Value.ShopId && p.IsTest == options.Value.IsTest &&
            (p.Status == PaymentSessionStatus.Created || p.Status == PaymentSessionStatus.Pending));

        var ids = await due.OrderBy(p => p.NextCheckAt).Select(p => p.Id).Take(20).ToListAsync(ct);

        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                var next = DateTime.UtcNow.AddMinutes(5);
                var claimed = await due.Where(p => p.Id == id)
                    .ExecuteUpdateAsync(set => set.SetProperty(p => p.NextCheckAt, next), ct);

                if (claimed == 0)
                    continue;

                var session = await db.PaymentSessions.SingleAsync(p => p.Id == id, ct);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);

                timeout.CancelAfter(TimeSpan.FromSeconds(60));

                if (session.Status == PaymentSessionStatus.Created)
                {
                    var result = await processor.CreateAsync(session, timeout.Token);
                    
                    if (result.IsFailure)
                        logger.LogError("Ошибка создания платежа {Id}. {Code}: {Message}",
                            id.Value, result.Error.Code, result.Error.Message);
                }
                else if (session.Status == PaymentSessionStatus.Pending)
                {
                    var result = await processor.VerifyAsync(session, timeout.Token);
                    
                    if (result.IsFailure)
                        logger.LogError("Ошибка проверки платежа {Id}. {Code}: {Message}",
                            id.Value, result.Error.Code, result.Error.Message);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Ошибка фоновой проверки сессии {Id}", id.Value);
            }
            finally
            {
                db.ChangeTracker.Clear();
            }
        }
    }
}
