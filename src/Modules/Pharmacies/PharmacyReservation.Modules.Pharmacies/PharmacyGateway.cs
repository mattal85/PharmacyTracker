using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PharmacyReservation.BuildingBlocks.Integrations;
using PharmacyReservation.Modules.Pharmacies.Contracts;
using PharmacyReservation.Modules.Pharmacies.Domain;
using PharmacyReservation.Modules.Pharmacies.Infrastructure;
using PharmacyReservation.Modules.Pharmacies.Integration;

namespace PharmacyReservation.Modules.Pharmacies;

internal sealed class PharmacyGateway(
    DbContext dbContext,
    IPharmacyClientResolver clients,
    IOptions<IntegrationOptions> integrationOptions) : IPharmacyGateway
{
    public Task<PharmacyInfo?> FindActiveAsync(Guid pharmacyId, CancellationToken cancellationToken) =>
        dbContext.Pharmacies()
            .AsNoTracking()
            .Where(p => p.Id == pharmacyId && p.IsActive)
            .Select(p => new PharmacyInfo(p.Id, p.Name))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<PharmacyProduct>> GetProductsAsync(
        Guid pharmacyId,
        IReadOnlyCollection<string> productIds,
        CancellationToken cancellationToken)
    {
        var pharmacy = await GetAsync(pharmacyId, cancellationToken);
        return await CallAsync(
            pharmacy,
            (client, token) => client.GetProductsAsync(pharmacy.ExternalId, productIds, token),
            "Pharmacy.GetProducts",
            cancellationToken);
    }

    public async Task<ReserveItemsResult> ReserveItemsAsync(
        Guid pharmacyId,
        Guid orderReference,
        IReadOnlyList<ReserveItemLine> items,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var pharmacy = await GetAsync(pharmacyId, cancellationToken);
        var request = new ReserveItemsRequest(pharmacy.ExternalId, orderReference, items);
        return await CallAsync(
            pharmacy,
            (client, token) => client.ReserveItemsAsync(request, idempotencyKey, token),
            "Pharmacy.ReserveItems",
            cancellationToken);
    }

    public async Task<SubmitOrderResult> SubmitOrderAsync(
        Guid pharmacyId,
        Guid orderReference,
        string externalReservationId,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var pharmacy = await GetAsync(pharmacyId, cancellationToken);
        var request = new SubmitOrderRequest(pharmacy.ExternalId, externalReservationId, orderReference);
        return await CallAsync(
            pharmacy,
            (client, token) => client.SubmitOrderAsync(request, idempotencyKey, token),
            "Pharmacy.SubmitOrder",
            cancellationToken);
    }

    private Task<Pharmacy> GetAsync(Guid pharmacyId, CancellationToken cancellationToken) =>
        dbContext.Pharmacies().AsNoTracking().SingleAsync(p => p.Id == pharmacyId, cancellationToken);

    private Task<T> CallAsync<T>(
        Pharmacy pharmacy,
        Func<IPharmacyClient, CancellationToken, Task<T>> call,
        string operation,
        CancellationToken cancellationToken)
    {
        var client = clients.Resolve(pharmacy.Provider);
        return IntegrationCall.WithTimeoutAsync(
            token => call(client, token),
            integrationOptions.Value.Timeout,
            operation,
            cancellationToken);
    }
}
