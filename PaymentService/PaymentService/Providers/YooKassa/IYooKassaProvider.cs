using CSharpFunctionalExtensions;
using PaymentService.Models.Shared;

namespace PaymentService.Providers.YooKassa;

public interface IYooKassaProvider
{
    Task<Result<YooKassaPayment, Error>> CreatePaymentAsync(
        Guid sessionId, decimal amount, string currency, string returnUrl, CancellationToken ct);

    Task<Result<YooKassaPayment, Error>> GetPaymentAsync(string paymentId, CancellationToken ct);
}
