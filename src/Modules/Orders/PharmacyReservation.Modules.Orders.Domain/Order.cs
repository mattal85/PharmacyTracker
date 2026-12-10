namespace PharmacyReservation.Modules.Orders.Domain;

/// <summary>Order states (DesignDoc 4.11).</summary>
public enum OrderStatus
{
    Reserving,
    PendingPayment,
    Paid,
    SubmittedToPharmacy,
    ReadyForPickup,
    InDelivery,
    Delivered,
    Canceled,
    Expired,
    Refunding,
    Refunded,
}

/// <summary>Product snapshot taken from the pharmacy when the order is placed.</summary>
public sealed record OrderLine(string ProductId, string ProductName, decimal UnitPrice, decimal VatRate, int Quantity);

public sealed class InvalidOrderStatusTransitionException(Guid orderId, OrderStatus from, OrderStatus to)
    : InvalidOperationException($"Order {orderId} cannot change status from {from} to {to}.")
{
    public OrderStatus From { get; } = from;
    public OrderStatus To { get; } = to;
}

/// <summary>
/// Order aggregate. Every status change goes through <see cref="TransitionTo"/>, which enforces the state machine,
/// writes <see cref="OrderStatusHistory"/> and bumps <see cref="Version"/> (optimistic concurrency).
/// </summary>
public sealed class Order
{
    /// <summary>Column size of <see cref="CancellationReason"/> and the history reason.</summary>
    public const int MaxReasonLength = 500;

    private static readonly Dictionary<OrderStatus, OrderStatus[]> AllowedTransitions = new()
    {
        [OrderStatus.Reserving] = [OrderStatus.PendingPayment, OrderStatus.Canceled],
        [OrderStatus.PendingPayment] = [OrderStatus.Paid, OrderStatus.Expired, OrderStatus.Canceled],
        [OrderStatus.Paid] = [OrderStatus.SubmittedToPharmacy, OrderStatus.Refunding],
        [OrderStatus.SubmittedToPharmacy] = [OrderStatus.ReadyForPickup, OrderStatus.Refunding],
        [OrderStatus.ReadyForPickup] = [OrderStatus.InDelivery, OrderStatus.Refunding],
        [OrderStatus.InDelivery] = [OrderStatus.Delivered, OrderStatus.Refunding],
        [OrderStatus.Expired] = [OrderStatus.Refunding],
        [OrderStatus.Refunding] = [OrderStatus.Refunded],
        [OrderStatus.Delivered] = [],
        [OrderStatus.Canceled] = [],
        [OrderStatus.Refunded] = [],
    };

    private readonly List<OrderItem> _items = [];
    private readonly List<OrderStatusHistory> _statusHistory = [];

    private Order()
    {
    }

    public Guid Id { get; private set; }
    public Guid PharmacyId { get; private set; }
    public Guid? CustomerId { get; private set; }
    public OrderStatus Status { get; private set; }
    public decimal ItemsAmount { get; private set; }
    public decimal DeliveryFee { get; private set; }
    public decimal TotalAmount { get; private set; }
    public string Currency { get; private set; } = null!;
    public string IdempotencyKey { get; private set; } = null!;

    /// <summary>Hash of the request that created the order; detects a reused idempotency key (DesignDoc 4.2).</summary>
    public string RequestHash { get; private set; } = null!;

    public string TrackingTokenHash { get; private set; } = null!;
    public DateTime TrackingTokenExpiresAt { get; private set; }
    public string? CancellationReason { get; private set; }
    public int Version { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public OrderPersonalData PersonalData { get; private set; } = null!;
    public IReadOnlyList<OrderItem> Items => _items;
    public IReadOnlyList<OrderStatusHistory> StatusHistory => _statusHistory;

    public static Order Create(
        Guid id,
        Guid pharmacyId,
        Guid? customerId,
        string idempotencyKey,
        string requestHash,
        IReadOnlyList<OrderLine> lines,
        decimal deliveryFee,
        string currency,
        OrderPersonalData personalData,
        string trackingTokenHash,
        DateTime trackingTokenExpiresAt,
        DateTime now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(currency);
        ArgumentException.ThrowIfNullOrWhiteSpace(trackingTokenHash);
        ArgumentNullException.ThrowIfNull(personalData);
        if (!IsValidAmount(deliveryFee) || !lines.All(line => IsValidAmount(line.UnitPrice)))
        {
            throw new ArgumentException("Prices must be non-negative with at most two decimal places.", nameof(lines));
        }
        if (lines.Count == 0)
        {
            throw new ArgumentException("An order must contain at least one item.", nameof(lines));
        }

        var order = new Order
        {
            Id = id,
            PharmacyId = pharmacyId,
            CustomerId = customerId,
            Status = OrderStatus.Reserving,
            DeliveryFee = deliveryFee,
            Currency = currency,
            IdempotencyKey = idempotencyKey,
            RequestHash = requestHash,
            TrackingTokenHash = trackingTokenHash,
            TrackingTokenExpiresAt = trackingTokenExpiresAt,
            PersonalData = personalData,
            CreatedAt = now,
            UpdatedAt = now,
        };

        order._items.AddRange(lines.Select(line => OrderItem.Create(id, line)));
        order.ItemsAmount = order._items.Sum(item => item.LineTotal);
        order.TotalAmount = order.ItemsAmount + deliveryFee;
        order._statusHistory.Add(OrderStatusHistory.Create(id, order.Version, null, OrderStatus.Reserving, now, "Order placed"));
        return order;
    }

    public bool CanTransitionTo(OrderStatus next) => AllowedTransitions[Status].Contains(next);

    public void MarkReserved(DateTime now) =>
        TransitionTo(OrderStatus.PendingPayment, now, "Items reserved in pharmacy");

    public void MarkPaid(DateTime now) =>
        TransitionTo(OrderStatus.Paid, now, "Payment confirmed by provider");

    public void MarkSubmittedToPharmacy(DateTime now) =>
        TransitionTo(OrderStatus.SubmittedToPharmacy, now, "Order accepted by pharmacy");

    public void Cancel(string reason, DateTime now) => Close(OrderStatus.Canceled, reason, now);

    public void Expire(string reason, DateTime now) => Close(OrderStatus.Expired, reason, now);

    /// <summary>The money has to go back to the customer.</summary>
    public void StartRefund(string reason, DateTime now) => Close(OrderStatus.Refunding, reason, now);

    /// <summary>Amounts are stored with two decimals; anything finer would be silently rounded by the database.</summary>
    public static bool IsValidAmount(decimal amount) => amount >= 0 && decimal.Round(amount, 2) == amount;

    private void Close(OrderStatus status, string reason, DateTime now)
    {
        // The reason may come from a pharmacy; an over-long text must not make the save fail.
        if (reason.Length > MaxReasonLength)
        {
            reason = reason[..MaxReasonLength];
        }

        TransitionTo(status, now, reason);
        CancellationReason = reason;
    }

    private void TransitionTo(OrderStatus next, DateTime now, string reason)
    {
        if (!CanTransitionTo(next))
        {
            throw new InvalidOrderStatusTransitionException(Id, Status, next);
        }

        Version++;
        _statusHistory.Add(OrderStatusHistory.Create(Id, Version, Status, next, now, reason));
        Status = next;
        UpdatedAt = now;
    }
}
