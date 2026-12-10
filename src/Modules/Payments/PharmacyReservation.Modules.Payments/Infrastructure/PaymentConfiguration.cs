using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PharmacyReservation.Modules.Payments.Domain;

namespace PharmacyReservation.Modules.Payments.Infrastructure;

// The foreign key to Orders is configured by the Persistence project, which owns the whole schema.
internal sealed class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> builder)
    {
        builder.ToTable("Payments", PaymentsDbContextExtensions.Schema);
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Type).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.ExternalPaymentId).HasMaxLength(100);
        builder.HasIndex(p => p.ExternalPaymentId);
        builder.Property(p => p.IdempotencyKey).HasMaxLength(100);
        builder.HasIndex(p => p.IdempotencyKey).IsUnique();
        builder.Property(p => p.Currency).HasMaxLength(3);
        builder.Property(p => p.FailureReason).HasMaxLength(500);

        // Two workers handling different events of one payment must not overwrite each other.
        builder.Property<byte[]>("RowVersion").IsRowVersion();

        // At most one pending payment per order, even when the same request is retried concurrently.
        builder.HasIndex(p => p.OrderId, "UX_Payments_OnePendingPaymentPerOrder")
            .IsUnique()
            .HasFilter("[Status] = 'Pending' AND [Type] = 'Payment'");
        builder.HasOne<Payment>().WithMany().HasForeignKey(p => p.ParentPaymentId).OnDelete(DeleteBehavior.Restrict);
    }
}

/// <summary>The module's own tables in the shared unit of work. Other modules never use these.</summary>
internal static class PaymentsDbContextExtensions
{
    public const string Schema = "payments";

    public static DbSet<Payment> Payments(this DbContext dbContext) => dbContext.Set<Payment>();
}
