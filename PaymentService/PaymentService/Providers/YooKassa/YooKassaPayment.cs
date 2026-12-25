namespace PaymentService.Providers.YooKassa;

public enum YooKassaPaymentStatus
{
    Pending,
    WaitingForCapture,
    Succeeded,
    Canceled
}

public sealed record YooKassaPayment(
    string Id,
    YooKassaPaymentStatus Status,
    decimal? Amount,
    string? Currency,
    string? AccountId,
    string? SessionId,
    bool? IsTest,
    bool Paid,
    bool HasRefund,
    string? ConfirmationUrl);
