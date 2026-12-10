using Microsoft.EntityFrameworkCore;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Modules.Payments.Domain;
using PharmacyReservation.Modules.Pharmacies.Domain;
using PharmacyReservation.Modules.Reservations.Domain;

namespace PharmacyReservation.Persistence;

/// <summary>
/// Foreign keys between tables of different modules. They protect data integrity in the shared database,
/// but no module navigates into another module's entities. Splitting a module into its own database
/// means dropping its keys here (DesignDoc 3.2; docs/Implementation.md, simplifications).
/// </summary>
internal static class CrossModuleRelationships
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>()
            .HasOne<Pharmacy>().WithMany().HasForeignKey(o => o.PharmacyId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Reservation>()
            .HasOne<Order>().WithMany().HasForeignKey(r => r.OrderId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<ReservationItem>()
            .HasOne<OrderItem>().WithMany().HasForeignKey(i => i.OrderItemId).OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Payment>()
            .HasOne<Order>().WithMany().HasForeignKey(p => p.OrderId).OnDelete(DeleteBehavior.Restrict);
    }
}
