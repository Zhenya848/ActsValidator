using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PaymentService.Models;
using PaymentService.Models.Shared.ValueObjects.Id;

namespace PaymentService.Configurations;

public class PaymentSessionConfiguration : IEntityTypeConfiguration<PaymentSession>
{
    public void Configure(EntityTypeBuilder<PaymentSession> builder)
    {
        builder.ToTable("payment_sessions");
        
        builder.Property(i => i.Id).HasConversion(i => i.Value, value => PaymentSessionId.Create(value));
        builder.HasKey(i => i.Id);
        
        builder.Property(ui => ui.UserId).IsRequired();
        builder.HasOne(p => p.Product).WithMany().HasForeignKey(i => i.ProductId)
            .OnDelete(DeleteBehavior.Restrict);
        
        builder.Property(s => s.Status).IsRequired().HasConversion<string>().IsConcurrencyToken();
        builder.Property(s => s.CreatedAt).IsRequired();
        builder.Property(s => s.Amount).HasPrecision(18, 2);
        builder.Property(s => s.Currency).HasMaxLength(3);
        builder.Property(s => s.YooKassaPaymentId).HasMaxLength(100).IsConcurrencyToken();
        
        builder.HasIndex(s => s.YooKassaPaymentId).IsUnique();
        builder.HasIndex(s => s.NextCheckAt).HasFilter("next_check_at IS NOT NULL");
    }
}
