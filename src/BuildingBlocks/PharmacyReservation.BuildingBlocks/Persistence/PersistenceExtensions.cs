using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using PharmacyReservation.SharedKernel.Domain;

namespace PharmacyReservation.BuildingBlocks.Persistence;

/// <summary>Seeds demo data on startup, when the host enables it. Modules register their own seeders.</summary>
public interface IDataSeeder
{
    Task SeedAsync(DbContext dbContext, CancellationToken cancellationToken);
}

public static class PersistenceExtensions
{
    public static bool IsUniqueConstraintViolation(this DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: 2601 or 2627 };

    public static void MapAddress<TOwner>(this OwnedNavigationBuilder<TOwner, Address> address)
        where TOwner : class
    {
        address.Property(a => a.Street).HasMaxLength(200);
        address.Property(a => a.BuildingNumber).HasMaxLength(20);
        address.Property(a => a.ApartmentNumber).HasMaxLength(20);
        address.Property(a => a.PostalCode).HasMaxLength(10);
        address.Property(a => a.City).HasMaxLength(100);
        address.Property(a => a.CountryCode).HasMaxLength(2);
    }
}
