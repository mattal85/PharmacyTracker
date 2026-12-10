namespace PharmacyReservation.Modules.Reservations.Contracts;

/// <summary>
/// Contract of the Reservations module. Methods only stage changes in the shared unit of work;
/// the caller decides when to save, so the reservation and order status change commit together.
/// </summary>
public interface IReservationService
{
    void CreatePending(Guid orderId, IEnumerable<Guid> orderItemIds);

    /// <summary>Reserves the items in the pharmacy, reusing the reservation's idempotency key on every retry.</summary>
    Task<ReservationAttemptResult> ReserveAsync(
        Guid orderId,
        Guid pharmacyId,
        IReadOnlyList<ReservationLine> lines,
        CancellationToken cancellationToken);

    /// <summary>True when the order's reservation is confirmed and had not expired at the given moment.</summary>
    Task<bool> IsActiveAsync(Guid orderId, DateTime at, CancellationToken cancellationToken);

    Task<string?> GetConfirmedExternalReservationIdAsync(Guid orderId, CancellationToken cancellationToken);

    Task MarkConsumedAsync(Guid orderId, CancellationToken cancellationToken);
}

public sealed record ReservationLine(string ProductId, int Quantity);

public enum ReservationAttemptOutcome
{
    Reserved,
    Rejected,

    /// <summary>Technical failure or timeout — the pharmacy may or may not have made the reservation.</summary>
    Unknown,
}

public sealed record ReservationAttemptResult(ReservationAttemptOutcome Outcome, string? RejectionReason = null);
