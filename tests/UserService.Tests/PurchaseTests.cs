using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PaymentMessaging.Contracts.Messaging;
using UserService.Domain.Shared.Payment;
using UserService.Domain.User;
using UserService.Infrastructure.Consumers;
using UserService.Infrastructure.DbContexts;
using Xunit;

namespace UserService.Tests;

public class PurchaseTests
{
    [PostgresFact]
    public async Task RepeatedAndDistinctPurchasesAreAppliedExactlyOnce()
    {
        await using var temp = await TemporaryDatabase.CreateAsync();
        AuthDbContext Open() => new(temp.Configuration, NullLoggerFactory.Instance);
        await using var db = Open();
        await db.Database.EnsureCreatedAsync();
        var user = User.CreateParticipant("Test", "test@example.invalid", new Role { Name = "Participant" });
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var start = user.UserAccess.TokenBalance;
        var products = new Products([new ProductData { ProductId = "10_collations", Amount = 10 },
                                     new ProductData { ProductId = "month", Months = 1 }]);

        async Task Deliver(ProductWasBoughtEvent purchase)
        {
            await using var context = Open();
            var consumer = new ProductWasBoughtConsumer(context, NullLogger<ProductWasBoughtConsumer>.Instance, products);
            await consumer.ApplyAsync(purchase, CancellationToken.None);
        }

        var first = new ProductWasBoughtEvent(Guid.NewGuid(), user.Id, "10_collations");
        var second = first with { Id = Guid.NewGuid() };
        await Task.WhenAll(Deliver(first), Deliver(first), Deliver(second));
        var subscription = first with { Id = Guid.NewGuid(), ProductId = "month" };
        await Deliver(subscription);
        await Deliver(subscription);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Deliver(first with { Id = Guid.NewGuid(), ProductId = "unknown" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Deliver(first with { Id = Guid.NewGuid(), UserId = Guid.NewGuid() }));

        var access = (await db.Users.AsNoTracking().SingleAsync()).UserAccess;
        Assert.Equal(start + 20, access.TokenBalance);
        Assert.True(access.IsSubscribed);
        Assert.True(access.SubscriptionExpireAt < DateTime.UtcNow.AddMonths(1).AddDays(1));
        Assert.Equal(3, await db.ProcessedEvents.CountAsync());
    }
}
