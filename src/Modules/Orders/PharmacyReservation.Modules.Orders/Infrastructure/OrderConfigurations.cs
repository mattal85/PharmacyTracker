using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PharmacyReservation.BuildingBlocks.Persistence;
using PharmacyReservation.Modules.Orders.Domain;

namespace PharmacyReservation.Modules.Orders.Infrastructure;

// The foreign key to Pharmacies is configured by the Persistence project, which owns the whole schema.
internal sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.ToTable("Orders", OrdersDbContextExtensions.Schema);
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Id).ValueGeneratedNever();
        builder.Property(o => o.Status).HasConversion<string>().HasMaxLength(30);
        builder.Property(o => o.Currency).HasMaxLength(3);
        // Binary collation: keys that differ only in letter case are different keys.
        builder.Property(o => o.IdempotencyKey).HasMaxLength(100).UseCollation("Latin1_General_100_BIN2");
        builder.HasIndex(o => o.IdempotencyKey).IsUnique();
        builder.Property(o => o.RequestHash).HasMaxLength(64);
        builder.Property(o => o.TrackingTokenHash).HasMaxLength(64);
        builder.Property(o => o.CancellationReason).HasMaxLength(500);
        builder.Property(o => o.Version).IsConcurrencyToken();

        builder.HasMany(o => o.Items).WithOne().HasForeignKey(i => i.OrderId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(o => o.StatusHistory).WithOne().HasForeignKey(h => h.OrderId).OnDelete(DeleteBehavior.Cascade);

        builder.OwnsOne(o => o.PersonalData, personalData =>
        {
            personalData.ToTable("OrderPersonalData", OrdersDbContextExtensions.Schema);
            personalData.WithOwner().HasForeignKey("OrderId");

            personalData.OwnsOne(p => p.Buyer, buyer =>
            {
                buyer.Property(b => b.FirstName).HasMaxLength(100);
                buyer.Property(b => b.LastName).HasMaxLength(100);
                buyer.Property(b => b.Email).HasMaxLength(200);
                buyer.Property(b => b.PhoneNumber).HasMaxLength(30);
            });
            personalData.Navigation(p => p.Buyer).IsRequired();

            personalData.OwnsOne(p => p.Recipient, recipient =>
            {
                recipient.Property(r => r.FirstName).HasMaxLength(100);
                recipient.Property(r => r.LastName).HasMaxLength(100);
                recipient.Property(r => r.PhoneNumber).HasMaxLength(30);
                recipient.Property(r => r.DeliveryInstructions).HasMaxLength(500);
                recipient.OwnsOne(r => r.Address, address => address.MapAddress());
                recipient.Navigation(r => r.Address).IsRequired();
            });
            personalData.Navigation(p => p.Recipient).IsRequired();

            personalData.OwnsOne(p => p.Invoice, invoice =>
            {
                // Non-nullable Type tells EF whether the optional invoice exists.
                invoice.Property(i => i.Type).HasConversion<string>().HasMaxLength(20);
                invoice.Property(i => i.FirstName).HasMaxLength(100);
                invoice.Property(i => i.LastName).HasMaxLength(100);
                invoice.Property(i => i.CompanyName).HasMaxLength(200);
                invoice.Property(i => i.TaxIdentificationNumber).HasMaxLength(20);
                invoice.OwnsOne(i => i.Address, address => address.MapAddress());
                invoice.Navigation(i => i.Address).IsRequired();
            });
        });
        builder.Navigation(o => o.PersonalData).IsRequired();
    }
}

internal sealed class OrderItemConfiguration : IEntityTypeConfiguration<OrderItem>
{
    public void Configure(EntityTypeBuilder<OrderItem> builder)
    {
        builder.ToTable("OrderItems", OrdersDbContextExtensions.Schema);
        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).ValueGeneratedNever();
        builder.Property(i => i.ProductId).HasMaxLength(100);
        builder.Property(i => i.ProductName).HasMaxLength(200);
        builder.Property(i => i.VatRate).HasPrecision(5, 4);
        builder.Ignore(i => i.LineTotal);
    }
}

internal sealed class OrderStatusHistoryConfiguration : IEntityTypeConfiguration<OrderStatusHistory>
{
    public void Configure(EntityTypeBuilder<OrderStatusHistory> builder)
    {
        builder.ToTable("OrderStatusHistory", OrdersDbContextExtensions.Schema);
        builder.HasKey(h => h.Id);
        builder.Property(h => h.Id).ValueGeneratedNever();
        builder.Property(h => h.PreviousStatus).HasConversion<string>().HasMaxLength(30);
        builder.Property(h => h.NewStatus).HasConversion<string>().HasMaxLength(30);
        builder.Property(h => h.Reason).HasMaxLength(500);
        builder.Property(h => h.TraceId).HasMaxLength(64);
    }
}

/// <summary>The module's own tables in the shared unit of work. Other modules never use these.</summary>
internal static class OrdersDbContextExtensions
{
    public const string Schema = "orders";

    public static DbSet<Order> Orders(this DbContext dbContext) => dbContext.Set<Order>();
}
