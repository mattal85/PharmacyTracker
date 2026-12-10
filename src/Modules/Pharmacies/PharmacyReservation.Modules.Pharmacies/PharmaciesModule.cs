using Microsoft.EntityFrameworkCore;
using PharmacyReservation.BuildingBlocks.Cqrs;
using PharmacyReservation.BuildingBlocks.Persistence;
using PharmacyReservation.Modules.Pharmacies.Contracts;
using PharmacyReservation.Modules.Pharmacies.Domain;
using PharmacyReservation.Modules.Pharmacies.Infrastructure;
using PharmacyReservation.Modules.Pharmacies.Integration;
using PharmacyReservation.SharedKernel.Domain;

namespace PharmacyReservation.Modules.Pharmacies;

public static class PharmaciesModule
{
    public static IServiceCollection AddPharmaciesModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddCqrsHandlers(typeof(PharmaciesModule).Assembly);
        services.AddScoped<IPharmacyGateway, PharmacyGateway>();

        // One adapter per provider, selected by Pharmacy.Provider (DesignDoc 5.2).
        services.AddSingleton<IPharmacyClientResolver, PharmacyClientResolver>();
        services.AddSingleton<FakePharmacyClient>();
        services.AddKeyedSingleton<IPharmacyClient>(
            PharmacyProvider.Fake,
            (provider, _) => provider.GetRequiredService<FakePharmacyClient>());

        services.AddScoped<IDataSeeder, DemoPharmacySeeder>();
        return services;
    }
}

public static class DemoPharmacy
{
    public static readonly Guid Id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    public static Pharmacy Create() => new(
        Id,
        "Apteka Demo",
        PharmacyProvider.Fake,
        "DEMO-001",
        new Address
        {
            Street = "Marszałkowska",
            BuildingNumber = "10",
            PostalCode = "00-001",
            City = "Warszawa",
            CountryCode = "PL",
        });
}

internal sealed class DemoPharmacySeeder : IDataSeeder
{
    public async Task SeedAsync(DbContext dbContext, CancellationToken cancellationToken)
    {
        if (await dbContext.Pharmacies().AnyAsync(p => p.Id == DemoPharmacy.Id, cancellationToken))
        {
            return;
        }

        dbContext.Pharmacies().Add(DemoPharmacy.Create());
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
