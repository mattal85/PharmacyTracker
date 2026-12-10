using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PharmacyReservation.BuildingBlocks.Persistence;
using PharmacyReservation.Modules.Pharmacies.Domain;

namespace PharmacyReservation.Modules.Pharmacies.Infrastructure;

internal sealed class PharmacyConfiguration : IEntityTypeConfiguration<Pharmacy>
{
    public void Configure(EntityTypeBuilder<Pharmacy> builder)
    {
        builder.ToTable("Pharmacies", PharmaciesDbContextExtensions.Schema);
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.Name).HasMaxLength(200);
        builder.Property(p => p.Provider).HasConversion<string>().HasMaxLength(50);
        builder.Property(p => p.ExternalId).HasMaxLength(100);
        builder.OwnsOne(p => p.PickupAddress, address => address.MapAddress());
        builder.Navigation(p => p.PickupAddress).IsRequired();
    }
}

/// <summary>The module's own tables in the shared unit of work. Other modules never use these.</summary>
internal static class PharmaciesDbContextExtensions
{
    public const string Schema = "pharmacies";

    public static DbSet<Pharmacy> Pharmacies(this DbContext dbContext) => dbContext.Set<Pharmacy>();
}
