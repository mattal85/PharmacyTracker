using PharmacyReservation.BuildingBlocks.Cqrs;
using PharmacyReservation.Modules.Reservations.Contracts;

namespace PharmacyReservation.Modules.Reservations;

public static class ReservationsModule
{
    public static IServiceCollection AddReservationsModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddCqrsHandlers(typeof(ReservationsModule).Assembly);
        services.AddScoped<IReservationService, ReservationService>();
        return services;
    }
}
