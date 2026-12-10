namespace PharmacyReservation.Modules.Reservations.Domain;

public enum ReservationStatus
{
    Pending,
    Confirmed,
    Failed,
    Released,
    Expired,
    Consumed,
}

public enum ReservationItemStatus
{
    Pending,
    Reserved,
    Failed,
    Released,
}

/// <summary>Local mirror of a reservation in the pharmacy system — not the source of truth for stock (DesignDoc 5.6).</summary>
public sealed class Reservation
{
    private readonly List<ReservationItem> _items = [];

    private Reservation()
    {
    }

    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }
    public string? ExternalReservationId { get; private set; }
    public string IdempotencyKey { get; private set; } = null!;
    public ReservationStatus Status { get; private set; }
    public DateTime? ExpiresAt { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public IReadOnlyList<ReservationItem> Items => _items;

    public static Reservation Create(Guid orderId, IEnumerable<Guid> orderItemIds, DateTime now)
    {
        var id = Guid.CreateVersion7();
        var reservation = new Reservation
        {
            Id = id,
            OrderId = orderId,
            // Generated once and saved before the first call, so every retry reuses it (DesignDoc 8.1).
            IdempotencyKey = $"reservation-{id:N}",
            Status = ReservationStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now,
        };

        reservation._items.AddRange(orderItemIds.Select(orderItemId => ReservationItem.Create(id, orderItemId)));
        return reservation;
    }

    public void Confirm(string externalReservationId, DateTime expiresAt, DateTime now)
    {
        EnsureStatus(ReservationStatus.Pending);
        ExternalReservationId = externalReservationId;
        ExpiresAt = expiresAt;
        SetStatus(ReservationStatus.Confirmed, ReservationItemStatus.Reserved, now);
    }

    public void Reject(DateTime now)
    {
        EnsureStatus(ReservationStatus.Pending);
        SetStatus(ReservationStatus.Failed, ReservationItemStatus.Failed, now);
    }

    public void MarkConsumed(DateTime now)
    {
        EnsureStatus(ReservationStatus.Confirmed);
        Status = ReservationStatus.Consumed;
        UpdatedAt = now;
    }

    private void SetStatus(ReservationStatus status, ReservationItemStatus itemStatus, DateTime now)
    {
        Status = status;
        UpdatedAt = now;
        foreach (var item in _items)
        {
            item.Status = itemStatus;
        }
    }

    private void EnsureStatus(ReservationStatus expected)
    {
        if (Status != expected)
        {
            throw new InvalidOperationException($"Reservation {Id} is {Status}, expected {expected}.");
        }
    }
}

/// <summary>Order item covered by a reservation; enables per-item compensation in the Saga variant (DesignDoc 5.7).</summary>
public sealed class ReservationItem
{
    private ReservationItem()
    {
    }

    public Guid Id { get; private set; }
    public Guid ReservationId { get; private set; }
    public Guid OrderItemId { get; private set; }
    public string? ExternalReservationItemId { get; private set; }
    public ReservationItemStatus Status { get; internal set; }

    internal static ReservationItem Create(Guid reservationId, Guid orderItemId) => new()
    {
        Id = Guid.CreateVersion7(),
        ReservationId = reservationId,
        OrderItemId = orderItemId,
        Status = ReservationItemStatus.Pending,
    };
}
