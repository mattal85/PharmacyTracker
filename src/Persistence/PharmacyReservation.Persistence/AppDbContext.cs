using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using PharmacyReservation.BuildingBlocks.Messaging;
using PharmacyReservation.Modules.Orders;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Modules.Payments;
using PharmacyReservation.Modules.Payments.Domain;
using PharmacyReservation.Modules.Pharmacies;
using PharmacyReservation.Modules.Pharmacies.Domain;
using PharmacyReservation.Modules.Reservations;
using PharmacyReservation.Modules.Reservations.Domain;

namespace PharmacyReservation.Persistence;

/// <summary>
/// One unit of work for all modules. Modules depend on <see cref="DbContext"/> only and each one touches
/// its own tables in its own schema; cross-module operations go through module contracts (DesignDoc 3.2).
/// The typed sets below are for tooling and tests.
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Pharmacy> Pharmacies => Set<Pharmacy>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<WebhookInboxMessage> WebhookInbox => Set<WebhookInboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OutboxMessage).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PharmaciesModule).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OrdersModule).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ReservationsModule).Assembly);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PaymentsModule).Assembly);
        CrossModuleRelationships.Configure(modelBuilder);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<decimal>().HavePrecision(18, 2);

        // All timestamps are stored in UTC; mark them as UTC when reading so the API serializes them with "Z".
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        value => value,
        value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
