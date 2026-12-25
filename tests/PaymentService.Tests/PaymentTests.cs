using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PaymentService.DbContexts;
using PaymentService.Features;
using PaymentService.Hosts.Payments;
using PaymentService.Models;
using PaymentService.Models.Shared;
using PaymentService.Models.Shared.ValueObjects.Id;
using PaymentService.Models.YandexKassa;
using PaymentService.Options;
using PaymentService.Providers.YooKassa;
using PaymentService.Services;
using Xunit;
using YK = Yandex.Checkout.V3;
using Status = PaymentService.Models.ValueObjects.PaymentSessionStatus;

namespace PaymentService.Tests;

public class PaymentTests
{
    private static readonly IOptions<YandexKassaOptions> Shop =
        Microsoft.Extensions.Options.Options.Create(new YandexKassaOptions { ShopId = 123, IsTest = false });

    private static PaymentSession NewSession(bool test = false) => PaymentSession.Create(
        PaymentSessionId.AddNewId(), Guid.NewGuid(), "test@example.invalid", "10_collations",
        DateTime.UtcNow, 289m, 123, test).Value;

    private static AppDbContext Open(TemporaryDatabase db) => new(db.Configuration, NullLoggerFactory.Instance);

    private static PaymentProcessor Processor(
        AppDbContext db, YK.AsyncClient client, IOptions<YandexKassaOptions>? shop = null) =>
        new(db, new YooKassaProvider(client, NullLogger<YooKassaProvider>.Instance),
            shop ?? Shop, NullLogger<PaymentProcessor>.Instance);

    [Fact]
    public void PaymentMustMatchTheOriginalOrder()
    {
        var session = NewSession();
        session.BindPayment("payment");
        var payment = new YooKassaPayment("payment", YooKassaPaymentStatus.Succeeded, 289m,
            "RUB", "123", session.Id.Value.ToString(), IsTest: false, Paid: true, HasRefund: false,
            ConfirmationUrl: null);
        Assert.True(PaymentProcessor.MatchesOrder(session, payment));
        YooKassaPayment[] mismatches =
        [
            payment with { IsTest = true }, payment with { IsTest = null }, payment with { AccountId = "999" },
            payment with { Amount = 289.01m }, payment with { Currency = "EUR" },
            payment with { SessionId = null }, payment with { Id = "another-payment" }
        ];
        Assert.All(mismatches, other => Assert.False(PaymentProcessor.MatchesOrder(session, other)));
    }

    [PostgresFact]
    public async Task RejectedOrderStopsRetriesWhileAnUnknownOutcomeKeepsTheSessionRecoverable()
    {
        await using var temp = await TemporaryDatabase.CreateAsync();
        await using var db = Open(temp);
        await db.Database.MigrateAsync();
        db.Products.Add(Product.Create("10_collations", 289).Value);
        var order = NewSession();
        db.PaymentSessions.Add(order);
        await db.SaveChangesAsync();

        var api = new FakeApi(order) { ErrorStatus = HttpStatusCode.InternalServerError };
        using var sdk = api.Client();
        var service = Processor(db, sdk);
        var unknown = await service.CreateAsync(order, CancellationToken.None);
        Assert.True(unknown.IsFailure);
        Assert.Equal("yookassa.request.failed", unknown.Error.Code);
        var saved = await db.PaymentSessions.AsNoTracking().SingleAsync();
        Assert.Equal(Status.Created, saved.Status);
        Assert.NotNull(saved.NextCheckAt);

        api.ErrorStatus = HttpStatusCode.BadRequest;
        var rejected = await service.CreateAsync(order, CancellationToken.None);
        Assert.True(rejected.IsSuccess);
        Assert.Equal(Status.RequiresReview, rejected.Value.Status);
        Assert.Null(rejected.Value.Url);
        saved = await db.PaymentSessions.AsNoTracking().SingleAsync();
        Assert.Equal(Status.RequiresReview, saved.Status);
        Assert.Null(saved.NextCheckAt);
        Assert.Single(api.Keys.Distinct());
        Assert.False(await db.Receipts.AnyAsync());
        Assert.False(await db.OutboxMessages.AnyAsync());
    }

    [Fact]
    public async Task InvalidSessionReturnsAnErrorBeforeCallingTheProvider()
    {
        await using var db = new AppDbContext(new ConfigurationBuilder().Build(), NullLoggerFactory.Instance);
        var order = NewSession();
        var api = new FakeApi(order);
        using var sdk = api.Client();
        var service = Processor(db, sdk);

        var verification = await service.VerifyAsync(order, CancellationToken.None);
        Assert.Equal("payment.session.not.pending", verification.Error.Code);
        order.BindPayment(api.PaymentId);
        var duplicate = await service.CreateAsync(order, CancellationToken.None);
        Assert.Equal("payment.session.not.new", duplicate.Error.Code);
        var wrongShop = await service.CreateAsync(NewSession(test: true), CancellationToken.None);
        Assert.Equal("payment.shop.mismatch", wrongShop.Error.Code);
        Assert.Empty(api.Keys);
    }

    [PostgresFact]
    public async Task ReceiptValidationFailureRollsBackStatusAndDoesNotStageAnEvent()
    {
        await using var temp = await TemporaryDatabase.CreateAsync();
        await using var db = Open(temp);
        await db.Database.MigrateAsync();
        db.Products.Add(Product.Create("10_collations", 289).Value);
        var order = NewSession();
        var api = new FakeApi(order);
        order.BindPayment(api.PaymentId);
        db.PaymentSessions.Add(order);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("UPDATE payment_sessions SET user_email = 'invalid'");
        using var client = api.Client();
        var result = await Processor(db, client).VerifyAsync(
            await db.PaymentSessions.AsNoTracking().SingleAsync(), CancellationToken.None);
        Assert.True(result.IsFailure);
        Assert.Equal(Status.Pending, (await db.PaymentSessions.AsNoTracking().SingleAsync()).Status);
        Assert.Empty(db.OutboxMessages.Local);
        Assert.False(await db.OutboxMessages.AnyAsync());
        Assert.False(await db.Receipts.AnyAsync());
    }

    [PostgresFact]
    public async Task CreateChecksEmailAndSendsTheServerPriceAndSessionId()
    {
        await using var temp = await TemporaryDatabase.CreateAsync();
        await using var db = Open(temp);
        await db.Database.MigrateAsync();
        var product = Product.Create("10_collations", 289).Value;
        db.Products.Add(product);
        await db.SaveChangesAsync();
        var api = new FakeApi(NewSession());
        using var sdk = api.Client();
        var processor = Processor(db, sdk);
        var user = Guid.NewGuid();

        Task<IResult> Buy(string verified) => CreatePayment.Handler(
            new CreatePayment.CreatePaymentRequest(product.Id),
            new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(CustomClaims.Sub, user.ToString()),
                new Claim(CustomClaims.Email, "test@example.invalid"),
                new Claim(CustomClaims.EmailVerified, verified)
            }, "test")),
            db, processor, Shop, NullLogger<CreatePayment>.Instance, CancellationToken.None);

        Assert.Equal(400, ((IStatusCodeHttpResult)await Buy("wrong")).StatusCode);
        Assert.Empty(api.Keys);
        var response = (IValueHttpResult)await Buy("true");
        Assert.Equal("https://test.invalid/pay", Assert.IsType<Envelope>(response.Value).Result);
        var session = await db.PaymentSessions.AsNoTracking().SingleAsync();
        Assert.Equal(Status.Pending, session.Status);
        Assert.Equal(user, session.UserId);
        Assert.Equal(api.PaymentId, session.YooKassaPaymentId);
        Assert.Equal(session.Id.Value.ToString(), api.Keys.Single());
        Assert.Equal(289m, session.Amount);
        product.Archive();
        await db.SaveChangesAsync();
        Assert.Equal(404, ((IStatusCodeHttpResult)await Buy("true")).StatusCode);
        Assert.Single(api.Keys);
    }

    [PostgresFact]
    public async Task MigrationPreservesLegacyPendingSessionsWithoutReprocessingThem()
    {
        await using var temp = await TemporaryDatabase.CreateAsync();
        await using var db = Open(temp);
        await db.GetService<IMigrator>().MigrateAsync("20260917144953_init_4");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO products (id, price) VALUES ('10_collations', 349);
            INSERT INTO payment_sessions (id, user_id, user_email, product_id, status, created_at)
            VALUES (gen_random_uuid(), gen_random_uuid(), 'test@example.invalid', '10_collations', 'Pending', now());
            """);
        await db.Database.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        var old = await db.PaymentSessions.SingleAsync();
        Assert.Equal(Status.Pending, old.Status);
        Assert.Null(old.Amount);
        Assert.Null(old.NextCheckAt);
        Assert.Null(old.YooKassaPaymentId);
        Assert.True((await db.Products.SingleAsync()).IsActive);
    }

    [PostgresFact]
    public async Task WebhooksAreAtomicAndRepeatable()
    {
        await using var temp = await TemporaryDatabase.CreateAsync();
        await using var db = Open(temp);
        await db.Database.MigrateAsync();
        db.Products.Add(Product.Create("10_collations", 349).Value);
        var order = NewSession();
        var api = new FakeApi(order);
        using var sdk = api.Client();
        var processor = Processor(db, sdk);

        async Task<int?> Notify(FakeApi source, string evt = "payment.succeeded")
        {
            await using var ctx = Open(temp);
            using var client = source.Client();
            var service = Processor(ctx, client);
            var body = new CatchNotificationRequest("notification", evt, new NotificationObject(source.PaymentId));
            var response = await CatchPurchaseNotification.Handler(body, ctx, service,
                NullLogger<CatchPurchaseNotification>.Instance, CancellationToken.None);
            return ((IStatusCodeHttpResult)response).StatusCode;
        }

        Assert.Equal(503, await Notify(api));
        Assert.Equal(200, await Notify(api, "refund.succeeded"));
        db.PaymentSessions.Add(order);
        await db.SaveChangesAsync();
        var creation = await processor.CreateAsync(order, CancellationToken.None);
        Assert.True(creation.IsSuccess);
        Assert.Equal(Status.Pending, creation.Value.Status);
        Assert.Equal("https://test.invalid/pay", creation.Value.Url);
        Assert.Equal(order.Id.Value.ToString(), api.Keys.Single());

        api.ErrorStatus = HttpStatusCode.InternalServerError;
        Assert.Equal(503, await Notify(api));
        Assert.Equal(Status.Pending, (await db.PaymentSessions.AsNoTracking().SingleAsync()).Status);
        api.ErrorStatus = null;
        api.State = "pending";
        Assert.Equal(503, await Notify(api));
        api.State = "succeeded";
        Assert.Equal(503, await Notify(api, "payment.canceled"));
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE receipts ADD CONSTRAINT simulate_failure CHECK (amount < 0)");
        Assert.Equal(503, await Notify(api));
        Assert.Equal(Status.Pending, (await db.PaymentSessions.AsNoTracking().SingleAsync()).Status);
        Assert.Empty(await db.OutboxMessages.ToListAsync());
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE receipts DROP CONSTRAINT simulate_failure");

        var results = await Task.WhenAll(Notify(api), Notify(api), Notify(api));
        Assert.All(results, result => Assert.Equal(200, result));
        Assert.Equal(200, await Notify(api));
        Assert.Equal(Status.Completed, (await db.PaymentSessions.AsNoTracking().SingleAsync()).Status);
        var message = await db.OutboxMessages.SingleAsync();
        Assert.Equal(order.Id.Value, message.Id.Value);
        Assert.Equal(order.Id.Value, JsonDocument.Parse(message.Payload).RootElement.GetProperty("Id").GetGuid());
        var receipt = await db.Receipts.SingleAsync();
        Assert.Equal(289m, receipt.Amount);
        Assert.Equal(order.Id.Value, receipt.Id.Value);

        foreach (var state in new[] { "canceled", "unpaid", "refunded", "mismatch" })
        {
            var other = NewSession();
            var otherApi = new FakeApi(other) { State = state };
            other.BindPayment(otherApi.PaymentId);
            db.PaymentSessions.Add(other);
            await db.SaveChangesAsync();
            var evt = state == "canceled" ? "payment.canceled" : "payment.succeeded";
            Assert.Equal(200, await Notify(otherApi, evt));
            var saved = await db.PaymentSessions.AsNoTracking().SingleAsync(s => s.Id == other.Id);
            Assert.Equal(state == "canceled" ? Status.Failed : Status.RequiresReview, saved.Status);
        }
        Assert.Equal(1, await db.OutboxMessages.CountAsync());
        Assert.Equal(1, await db.Receipts.CountAsync());
    }

    [PostgresFact]
    public async Task LostResponseReusesTheKeyAndJobCompletesWithoutSendingTestReceipt()
    {
        await using var temp = await TemporaryDatabase.CreateAsync();
        await using var db = Open(temp);
        await db.Database.MigrateAsync();
        db.Products.Add(Product.Create("10_collations", 289).Value);
        var order = NewSession(test: true);
        db.PaymentSessions.Add(order);
        await db.SaveChangesAsync();
        var shop = Microsoft.Extensions.Options.Options.Create(new YandexKassaOptions { ShopId = 123, IsTest = true });
        var api = new FakeApi(order) { LoseResponse = true };
        using var client = api.Client();
        var service = Processor(db, client, shop);
        await Assert.ThrowsAsync<HttpRequestException>(() => service.CreateAsync(order, CancellationToken.None));
        Assert.Equal(Status.Created, order.Status);
        var checker = new CheckPaymentsService(db, service, shop, NullLogger<CheckPaymentsService>.Instance);
        for (var i = 0; i < 2; i++)
        {
            db.ChangeTracker.Clear();
            await db.Database.ExecuteSqlRawAsync("UPDATE payment_sessions SET next_check_at = now() - interval '1 minute'");
            await checker.Execute(CancellationToken.None);
        }
        Assert.Equal(2, api.Keys.Count);
        Assert.Single(api.Keys.Distinct());
        Assert.Equal(Status.Completed, (await db.PaymentSessions.AsNoTracking().SingleAsync()).Status);
        Assert.Equal(1, await db.OutboxMessages.CountAsync());
        Assert.Empty(await db.Receipts.ToListAsync());
    }

    private sealed class FakeApi(PaymentSession session) : HttpMessageHandler
    {
        public string PaymentId { get; } = Guid.NewGuid().ToString();
        public string State { get; set; } = "succeeded";
        public HttpStatusCode? ErrorStatus { get; set; }
        public List<string> Keys { get; } = [];
        public bool LoseResponse { get; set; }

        public YK.AsyncClient Client() => new(new HttpClient(this, false)
            { BaseAddress = new Uri("https://test.invalid/") }, true, new YK.Client("123", "test"));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var create = request.Method == HttpMethod.Post;
            if (create)
            {
                Keys.Add(request.Headers.GetValues("Idempotence-Key").Single());
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var json = body.RootElement;
                Assert.Equal(Keys.Last(), json.GetProperty("metadata").GetProperty("paymentSessionId").GetString());
                Assert.Equal("RUB", json.GetProperty("amount").GetProperty("currency").GetString());
                Assert.Equal(289m, json.GetProperty("amount").GetProperty("value").GetDecimal());
                Assert.True(json.GetProperty("capture").GetBoolean());
                if (LoseResponse)
                {
                    LoseResponse = false;
                    throw new HttpRequestException("Simulated timeout");
                }
            }
            if (ErrorStatus is HttpStatusCode error)
            {
                return new HttpResponseMessage(error)
                {
                    Content = JsonContent.Create(new
                    {
                        type = "error", id = Guid.NewGuid().ToString(),
                        code = error == HttpStatusCode.BadRequest ? "invalid_request" : "internal_server_error",
                        description = "Synthetic error"
                    })
                };
            }

            var status = create ? "pending" : State is "canceled" or "pending" ? State : "succeeded";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new
                {
                    id = PaymentId, status, paid = status == "succeeded" && State != "unpaid",
                    test = session.IsTest, recipient = new { account_id = "123" },
                    amount = new { value = State == "mismatch" ? "289.01" : "289.00", currency = "RUB" },
                    refunded_amount = new { value = State == "refunded" ? "20.00" : "0.00", currency = "RUB" },
                    metadata = new { paymentSessionId = create ? Keys.Last() : session.Id.Value.ToString() },
                    confirmation = new { type = "redirect", confirmation_url = "https://test.invalid/pay" }
                })
            };
        }
    }
}
