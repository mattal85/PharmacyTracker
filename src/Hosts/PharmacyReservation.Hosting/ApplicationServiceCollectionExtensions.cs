using PharmacyReservation.BuildingBlocks;
using PharmacyReservation.Modules.Orders;
using PharmacyReservation.Modules.Payments;
using PharmacyReservation.Modules.Pharmacies;
using PharmacyReservation.Modules.Reservations;
using PharmacyReservation.Persistence;

namespace PharmacyReservation.Hosting;

public static class ApplicationServiceCollectionExtensions
{
    /// <summary>
    /// Registers infrastructure and all modules. Hosts add only what is specific to them:
    /// the API maps endpoints, the Worker runs the Inbox/Outbox processors.
    /// A new module is registered here and in <see cref="AppDbContext"/>.
    /// </summary>
    public static IServiceCollection AddPharmacyReservation(this IServiceCollection services, IConfiguration configuration) =>
        services
            .AddBuildingBlocks(configuration)
            .AddPersistence(configuration)
            .AddPharmaciesModule(configuration)
            .AddReservationsModule(configuration)
            .AddPaymentsModule(configuration)
            .AddOrdersModule(configuration);
}
