using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PaymentMessaging.Contracts.Messaging;
using UserService.Domain.Shared.Payment;
using UserService.Infrastructure.DbContexts;

namespace UserService.Infrastructure.Consumers;

public class ProductWasBoughtConsumer(
    AuthDbContext db,
    ILogger<ProductWasBoughtConsumer> logger,
    Products products) : IConsumer<ProductWasBoughtEvent>
{
    public Task Consume(ConsumeContext<ProductWasBoughtEvent> context) =>
        ApplyAsync(context.Message, context.CancellationToken);

    internal async Task ApplyAsync(ProductWasBoughtEvent purchase, CancellationToken ct)
    {
        if (purchase.Id == Guid.Empty || purchase.UserId == Guid.Empty)
            throw new InvalidOperationException("Missing purchase or user ID");

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Дубль — только конфликт ID покупки. Любая другая ошибка должна дойти до MassTransit.
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO processed_events (id, created_at)
            VALUES ({purchase.Id}, {DateTime.UtcNow})
            ON CONFLICT (id) DO NOTHING
            """, ct);

        if (inserted == 0)
        {
            logger.LogInformation("Покупка {Id} уже обработана", purchase.Id);
            return;
        }

        var product = products.Data.SingleOrDefault(p => p.ProductId == purchase.ProductId)
            ?? throw new InvalidOperationException($"Unknown product {purchase.ProductId}");
        if (product.Amount < 0 || product.Months < 0 || (product.Amount == 0 && product.Months == 0))
            throw new InvalidOperationException($"Invalid product {purchase.ProductId}");

        // Две разные покупки одного пользователя должны сложиться, даже если пришли одновременно.
        await db.Database.ExecuteSqlAsync($"SELECT id FROM users WHERE id = {purchase.UserId} FOR UPDATE", ct);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == purchase.UserId, ct)
            ?? throw new InvalidOperationException($"Unknown user {purchase.UserId}");

        user.UserAccess.TopUpBalance(product.Amount);
        if (product.Months > 0)
        {
            var subscription = user.UserAccess.Subscribe(product.Months);
            if (subscription.IsFailure)
                throw new InvalidOperationException(subscription.Error.Message);
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
