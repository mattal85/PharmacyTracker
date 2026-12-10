using PharmacyReservation.Modules.Pharmacies.Contracts;
using PharmacyReservation.Modules.Pharmacies.Domain;

namespace PharmacyReservation.Modules.Pharmacies.Integration;

/// <summary>
/// Adapter for one pharmacy provider's API. Internal to the module; other modules use <see cref="IPharmacyGateway"/>.
/// Implementations throw (or time out) on technical failures; business rejections are returned as results.
/// </summary>
public interface IPharmacyClient
{
    Task<IReadOnlyList<PharmacyProduct>> GetProductsAsync(
        string pharmacyExternalId,
        IReadOnlyCollection<string> productIds,
        CancellationToken cancellationToken);

    /// <summary>Atomically reserves all items. Repeated calls with the same key return the original result.</summary>
    Task<ReserveItemsResult> ReserveItemsAsync(
        ReserveItemsRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken);

    Task<SubmitOrderResult> SubmitOrderAsync(
        SubmitOrderRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken);
}

public sealed record ReserveItemsRequest(string PharmacyExternalId, Guid OrderReference, IReadOnlyList<ReserveItemLine> Items);

public sealed record SubmitOrderRequest(string PharmacyExternalId, string ExternalReservationId, Guid OrderReference);

internal interface IPharmacyClientResolver
{
    IPharmacyClient Resolve(PharmacyProvider provider);
}

/// <summary>Adapters are registered as keyed services, keyed by <see cref="PharmacyProvider"/>.</summary>
internal sealed class PharmacyClientResolver(IServiceProvider serviceProvider) : IPharmacyClientResolver
{
    public IPharmacyClient Resolve(PharmacyProvider provider) =>
        serviceProvider.GetRequiredKeyedService<IPharmacyClient>(provider);
}
