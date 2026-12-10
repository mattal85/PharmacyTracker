using System.Security.Cryptography;
using System.Text.Json;
using PharmacyReservation.SharedKernel.Cqrs;
using PharmacyReservation.Modules.Orders.Domain;

namespace PharmacyReservation.Modules.Orders.Features.PlaceOrder;

/// <param name="IdempotencyKey">Value of the <c>Idempotency-Key</c> header, stored as <c>Order.IdempotencyKey</c>.</param>
public sealed record PlaceOrderCommand(
    string IdempotencyKey,
    Guid PharmacyId,
    IReadOnlyList<PlaceOrderLine> Items,
    OrderPersonalData PersonalData) : ICommand<PlaceOrderResult>
{
    /// <summary>
    /// SHA-256 of the canonical request content (without the idempotency key), stored as <c>Order.RequestHash</c>.
    /// Items are sorted, so the same order sent with a different item order still matches (DesignDoc 4.2).
    /// </summary>
    public string ComputeRequestHash()
    {
        var canonical = new
        {
            PharmacyId,
            Items = Items.OrderBy(i => i.ProductId, StringComparer.Ordinal).ToList(),
            PersonalData,
        };

        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical)));
    }
}

public sealed record PlaceOrderLine(string ProductId, int Quantity);

/// <param name="IsNew">False when the request was a retry with an already used idempotency key.</param>
/// <param name="PaymentState">What the client can do about the payment; null unless the order is <c>PendingPayment</c>.</param>
public sealed record PlaceOrderResult(
    Guid OrderId,
    OrderStatus Status,
    decimal TotalAmount,
    string Currency,
    string? PaymentUrl,
    string TrackingToken,
    string? CancellationReason,
    bool IsNew,
    PaymentState? PaymentState);

public enum PaymentState
{
    /// <summary>Redirect the customer to <c>PaymentUrl</c>.</summary>
    Ready,

    /// <summary>Send the same <c>POST /orders</c> again.</summary>
    ProviderUnavailable,

    /// <summary>Start a new attempt with <c>POST /orders/{id}/payments</c>.</summary>
    PreviousAttemptFailed,

    /// <summary>Place a new order.</summary>
    ReservationExpired,

    /// <summary>The payment is confirmed; follow the order status.</summary>
    AlreadyPaid,

    /// <summary>An operator is checking an earlier payment; do not pay again.</summary>
    UnderReview,
}
