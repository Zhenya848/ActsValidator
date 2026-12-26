using System.Net.Mail;
using CSharpFunctionalExtensions;
using PaymentService.Models.Shared;
using PaymentService.Models.Shared.ValueObjects.Id;
using PaymentService.Models.ValueObjects;

namespace PaymentService.Models;

public class PaymentSession : Shared.Entity<PaymentSessionId>
{
    public Guid UserId { get; init; }
    public string UserEmail { get; init; } = null!;

    public Product Product { get; init; } = null!;
    public string ProductId { get; init; } = null!;
    public PaymentSessionStatus Status { get; private set; } = PaymentSessionStatus.Created;
    public DateTime CreatedAt { get; init; }
    
    public decimal? Amount { get; private init; }
    public string? Currency { get; private init; }
    public int? ShopId { get; private init; }
    public bool? IsTest { get; private init; }
    public string? YooKassaPaymentId { get; private set; }
    public DateTime? NextCheckAt { get; private set; }

    private PaymentSession(PaymentSessionId id) :  base(id)
    {
        
    }
    
    private PaymentSession(PaymentSessionId id, Guid userId, string userEmail, string productId, DateTime createdAt) : base(id)
    {
        UserId = userId;
        UserEmail = userEmail;
        ProductId = productId;
        CreatedAt = createdAt;
    }

    public static Result<PaymentSession, Error> Create(
        PaymentSessionId id, 
        Guid userId, 
        string userEmail,
        string productId,
        DateTime createdAt,
        decimal amount,
        int shopId,
        bool isTest)
    {
        if (MailAddress.TryCreate(userEmail, out _) == false)
            return Errors.General.ValueIsInvalid(nameof(userEmail));
        
        if (string.IsNullOrWhiteSpace(productId))
            return Errors.General.ValueIsRequired(nameof(productId));
        
        if (createdAt < DateTime.UtcNow.AddMinutes(-5))
            return Errors.General.ValueIsInvalid(nameof(createdAt));
        
        if (amount <= 0m || decimal.Round(amount, 2) != amount)
            return Errors.General.ValueIsInvalid("amount");

        if (shopId <= 0)
            return Errors.General.ValueIsInvalid("shopId");

        return new PaymentSession(id, userId, userEmail, productId, createdAt)
        {
            Amount = amount,
            Currency = "RUB",
            ShopId = shopId,
            IsTest = isTest,
            NextCheckAt = createdAt.AddMinutes(2)
        };
    }
    
    public UnitResult<Error> BindPayment(string paymentId)
    {
        if (string.IsNullOrWhiteSpace(paymentId))
            return Errors.General.ValueIsRequired(nameof(paymentId));

        if (Status != PaymentSessionStatus.Created || YooKassaPaymentId is not null)
            return Errors.General.Failure("Payment already assigned or session closed");

        YooKassaPaymentId = paymentId;
        Status = PaymentSessionStatus.Pending;
        NextCheckAt = DateTime.UtcNow.AddMinutes(5);

        return Result.Success<Error>();
    }
}
