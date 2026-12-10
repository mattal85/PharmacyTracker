using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PharmacyReservation.Modules.Reservations.Domain;

namespace PharmacyReservation.Modules.Reservations.Infrastructure;

// Foreign keys to the Orders tables are configured by the Persistence project, which owns the whole schema.
internal sealed class ReservationConfiguration : IEntityTypeConfiguration<Reservation>
{
    public void Configure(EntityTypeBuilder<Reservation> builder)
    {
        builder.ToTable("Reservations", ReservationsDbContextExtensions.Schema);
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.ExternalReservationId).HasMaxLength(100);
        builder.Property(r => r.IdempotencyKey).HasMaxLength(100);
        builder.HasIndex(r => r.IdempotencyKey).IsUnique();
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
        builder.HasMany(r => r.Items).WithOne().HasForeignKey(i => i.ReservationId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ReservationItemConfiguration : IEntityTypeConfiguration<ReservationItem>
{
    public void Configure(EntityTypeBuilder<ReservationItem> builder)
    {
        builder.ToTable("ReservationItems", ReservationsDbContextExtensions.Schema);
        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).ValueGeneratedNever();
        builder.Property(i => i.ExternalReservationItemId).HasMaxLength(100);
        builder.Property(i => i.Status).HasConversion<string>().HasMaxLength(20);
    }
}

/// <summary>The module's own tables in the shared unit of work. Other modules never use these.</summary>
internal static class ReservationsDbContextExtensions
{
    public const string Schema = "reservations";

    public static DbSet<Reservation> Reservations(this DbContext dbContext) => dbContext.Set<Reservation>();
}
