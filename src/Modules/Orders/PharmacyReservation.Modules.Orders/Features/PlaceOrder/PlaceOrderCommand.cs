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
/// <param name="PaymentFailed">True when the only payment attempts failed; a new one needs <c>POST /orders/{id}/payments</c>.</param>
public sealed record PlaceOrderResult(
    Guid OrderId,
    OrderStatus Status,
    decimal TotalAmount,
    string Currency,
    string? PaymentUrl,
    string TrackingToken,
    string? CancellationReason,
    bool IsNew,
    bool PaymentFailed = false,
    bool ReservationExpired = false);
