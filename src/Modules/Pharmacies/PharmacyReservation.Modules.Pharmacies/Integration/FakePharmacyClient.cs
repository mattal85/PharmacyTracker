using PharmacyReservation.Modules.Pharmacies.Contracts;

namespace PharmacyReservation.Modules.Pharmacies.Integration;

/// <summary>
/// In-memory pharmacy API: atomic, idempotent reservations against a small stock.
/// <see cref="SimulatedReservationLatency"/> delays the response <i>after</i> the reservation is made,
/// which simulates a lost response (DesignDoc 4.3, 8.1).
/// </summary>
public sealed class FakePharmacyClient(TimeProvider timeProvider) : IPharmacyClient
{
    public const string Currency = "PLN";
    public const string OutOfStockProductId = "DEMO-OUT-OF-STOCK";

    /// <summary>Priced with three decimals, which the order must refuse.</summary>
    public const string InvalidPriceProductId = "DEMO-BAD-PRICE";
    public static readonly TimeSpan ReservationLifetime = TimeSpan.FromMinutes(15);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, FakeProduct> _products = new()
    {
        ["APAP-500-24"] = new("Apap 500 mg, 24 tabletki", 12.99m, 0.08m, 1_000),
        ["IBUPROM-200-10"] = new("Ibuprom 200 mg, 10 tabletek", 9.49m, 0.08m, 1_000),
        ["RUTINOSCORBIN-150"] = new("Rutinoscorbin, 150 tabletek", 15.99m, 0.08m, 1_000),
        [InvalidPriceProductId] = new("Invalid price (demo)", 12.995m, 0.08m, 10),
        [OutOfStockProductId] = new("Produkt niedostępny (demo)", 5.00m, 0.23m, 0),
    };
    private readonly Dictionary<string, ReserveItemsResult> _reservations = [];
    private readonly Dictionary<string, SubmitOrderResult> _submittedOrders = [];

    public TimeSpan? SimulatedReservationLatency { get; set; }

    /// <summary>Number of next <see cref="SubmitOrderAsync"/> calls that fail with a network error.</summary>
    public int SimulatedSubmitFailures { get; set; }

    /// <summary>When set, <see cref="SubmitOrderAsync"/> refuses the order with this reason.</summary>
    public string? SimulatedSubmitRejection { get; set; }

    public int GetStock(string productId)
    {
        lock (_lock)
        {
            return _products[productId].Stock;
        }
    }

    public Task<IReadOnlyList<PharmacyProduct>> GetProductsAsync(
        string pharmacyExternalId,
        IReadOnlyCollection<string> productIds,
        CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            IReadOnlyList<PharmacyProduct> products = productIds
                .Where(_products.ContainsKey)
                .Select(id => new PharmacyProduct(id, _products[id].Name, _products[id].UnitPrice, _products[id].VatRate, Currency))
                .ToList();

            return Task.FromResult(products);
        }
    }

    public async Task<ReserveItemsResult> ReserveItemsAsync(
        ReserveItemsRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        ReserveItemsResult result;
        lock (_lock)
        {
            if (!_reservations.TryGetValue(idempotencyKey, out result!))
            {
                result = ReserveAll(request.Items);
                _reservations[idempotencyKey] = result;
            }
        }

        if (SimulatedReservationLatency is { } latency)
        {
            await Task.Delay(latency, timeProvider, cancellationToken);
        }

        return result;
    }

    public Task<SubmitOrderResult> SubmitOrderAsync(
        SubmitOrderRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (SimulatedSubmitFailures > 0)
            {
                SimulatedSubmitFailures--;
                throw new HttpRequestException("Simulated pharmacy outage.");
            }

            if (!_submittedOrders.TryGetValue(idempotencyKey, out var result))
            {
                result = SimulatedSubmitRejection is { } reason
                    ? SubmitOrderResult.Rejected(reason)
                    : SubmitOrderResult.Accepted($"PHO-{Guid.NewGuid():N}"[..16]);
                _submittedOrders[idempotencyKey] = result;
            }

            return Task.FromResult(result);
        }
    }

    // Caller holds the lock: availability check and stock decrement form one atomic operation.
    private ReserveItemsResult ReserveAll(IReadOnlyList<ReserveItemLine> items)
    {
        foreach (var item in items)
        {
            if (!_products.TryGetValue(item.ProductId, out var product))
            {
                return ReserveItemsResult.Rejected($"Unknown product {item.ProductId}.");
            }

            if (product.Stock < item.Quantity)
            {
                return ReserveItemsResult.Rejected($"Insufficient stock of {item.ProductId}.");
            }
        }

        foreach (var item in items)
        {
            _products[item.ProductId].Stock -= item.Quantity;
        }

        return ReserveItemsResult.Reserved(
            $"RES-{Guid.NewGuid():N}"[..16],
            timeProvider.GetUtcNow().UtcDateTime + ReservationLifetime);
    }

    private sealed class FakeProduct(string name, decimal unitPrice, decimal vatRate, int stock)
    {
        public string Name { get; } = name;
        public decimal UnitPrice { get; } = unitPrice;
        public decimal VatRate { get; } = vatRate;
        public int Stock { get; set; } = stock;
    }
}
