using System.Diagnostics;

namespace PharmacyReservation.Modules.Orders.Domain;

public sealed class OrderItem
{
    private OrderItem()
    {
    }

    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }
    public string ProductId { get; private set; } = null!;
    public string ProductName { get; private set; } = null!;

    /// <summary>Gross unit price at the time the order was placed.</summary>
    public decimal UnitPrice { get; private set; }

    public decimal VatRate { get; private set; }
    public int Quantity { get; private set; }

    /// <summary>Derived value, not stored (DesignDoc 5.1, rule 10).</summary>
    public decimal LineTotal => UnitPrice * Quantity;

    internal static OrderItem Create(Guid orderId, OrderLine line)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(line.ProductId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(line.Quantity);
        ArgumentOutOfRangeException.ThrowIfNegative(line.UnitPrice);

        return new OrderItem
        {
            Id = Guid.CreateVersion7(),
            OrderId = orderId,
            ProductId = line.ProductId,
            ProductName = line.ProductName,
            UnitPrice = line.UnitPrice,
            VatRate = line.VatRate,
            Quantity = line.Quantity,
        };
    }
}

/// <summary>Audit entry written in the same transaction as the status change (DesignDoc 5.10).</summary>
public sealed class OrderStatusHistory
{
    private OrderStatusHistory()
    {
    }

    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }

    /// <summary>The order's <c>Version</c> after this change. Two changes may share a timestamp, never a sequence.</summary>
    public int Sequence { get; private set; }

    public OrderStatus? PreviousStatus { get; private set; }
    public OrderStatus NewStatus { get; private set; }
    public DateTime ChangedAt { get; private set; }
    public string? Reason { get; private set; }
    public string? TraceId { get; private set; }

    internal static OrderStatusHistory Create(
        Guid orderId,
        int sequence,
        OrderStatus? previous,
        OrderStatus next,
        DateTime now,
        string? reason) => new()
    {
        Id = Guid.CreateVersion7(),
        OrderId = orderId,
        Sequence = sequence,
        PreviousStatus = previous,
        NewStatus = next,
        ChangedAt = now,
        Reason = reason,
        TraceId = Activity.Current?.TraceId.ToString(),
    };
}
