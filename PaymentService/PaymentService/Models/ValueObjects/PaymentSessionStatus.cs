namespace PaymentService.Models.ValueObjects;

public enum PaymentSessionStatus
{
    Created,
    Failed,
    Pending,
    Completed,
    RequiresReview
}
