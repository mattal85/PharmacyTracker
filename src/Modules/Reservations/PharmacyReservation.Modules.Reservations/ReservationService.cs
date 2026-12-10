using Microsoft.EntityFrameworkCore;
using PharmacyReservation.Modules.Pharmacies.Contracts;
using PharmacyReservation.Modules.Reservations.Contracts;
using PharmacyReservation.Modules.Reservations.Domain;
using PharmacyReservation.Modules.Reservations.Infrastructure;
using PharmacyReservation.SharedKernel.Integrations;

namespace PharmacyReservation.Modules.Reservations;

internal sealed class ReservationService(
    DbContext dbContext,
    IPharmacyGateway pharmacies,
    TimeProvider timeProvider,
    ILogger<ReservationService> logger) : IReservationService
{
    public void CreatePending(Guid orderId, IEnumerable<Guid> orderItemIds) =>
        dbContext.Reservations().Add(Reservation.Create(orderId, orderItemIds, Now));

    public async Task<ReservationAttemptResult> ReserveAsync(
        Guid orderId,
        Guid pharmacyId,
        IReadOnlyList<ReservationLine> lines,
        CancellationToken cancellationToken)
    {
        var reservation = await GetLatestAsync(orderId, cancellationToken);

        switch (reservation.Status)
        {
            case ReservationStatus.Confirmed:
                return new(ReservationAttemptOutcome.Reserved);
            case ReservationStatus.Failed:
                return new(ReservationAttemptOutcome.Rejected, "Reservation was rejected by the pharmacy.");
        }

        try
        {
            var items = lines.Select(l => new ReserveItemLine(l.ProductId, l.Quantity)).ToList();
            var result = await pharmacies.ReserveItemsAsync(pharmacyId, orderId, items, reservation.IdempotencyKey, cancellationToken);

            if (result.Outcome == ReserveItemsOutcome.Reserved)
            {
                reservation.Confirm(result.ExternalReservationId!, result.ExpiresAt!.Value, Now);
                return new(ReservationAttemptOutcome.Reserved);
            }

            reservation.Reject(Now);
            return new(ReservationAttemptOutcome.Rejected, result.RejectionReason);
        }
        catch (TransientIntegrationException exception)
        {
            // Timeout does not mean failure: keep the reservation Pending and retry later with the same key.
            logger.LogWarning(exception, "Reservation for order {OrderId} has an unknown outcome", orderId);
            return new(ReservationAttemptOutcome.Unknown);
        }
    }

    public async Task<bool> IsActiveAsync(Guid orderId, DateTime at, CancellationToken cancellationToken)
    {
        var reservation = await GetLatestAsync(orderId, cancellationToken);
        return reservation.Status == ReservationStatus.Confirmed && reservation.ExpiresAt > at;
    }

    public async Task<string?> GetConfirmedExternalReservationIdAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var reservation = await GetLatestAsync(orderId, cancellationToken);
        return reservation.Status is ReservationStatus.Confirmed or ReservationStatus.Consumed
            ? reservation.ExternalReservationId
            : null;
    }

    public async Task MarkConsumedAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var reservation = await GetLatestAsync(orderId, cancellationToken);
        if (reservation.Status == ReservationStatus.Confirmed)
        {
            reservation.MarkConsumed(Now);
        }
    }

    private Task<Reservation> GetLatestAsync(Guid orderId, CancellationToken cancellationToken) =>
        dbContext.Reservations()
            .Include(r => r.Items)
            .Where(r => r.OrderId == orderId)
            .OrderByDescending(r => r.CreatedAt)
            .FirstAsync(cancellationToken);

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;
}
