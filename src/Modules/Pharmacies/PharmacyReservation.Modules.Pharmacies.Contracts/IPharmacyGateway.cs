namespace PharmacyReservation.Modules.Pharmacies.Contracts;

/// <summary>
/// Contract of the Pharmacies module: access to the pharmacy's own system (DesignDoc 3.3, ADR-003).
/// Selects the adapter for the pharmacy's provider and applies the integration timeout.
/// Technical failures throw <see cref="SharedKernel.Integrations.TransientIntegrationException"/>;
/// business rejections are returned as results.
/// </summary>
public interface IPharmacyGateway
{
    /// <returns>Null when the pharmacy does not exist or is inactive.</returns>
    Task<PharmacyInfo?> FindActiveAsync(Guid pharmacyId, CancellationToken cancellationToken);

    /// <summary>Current product data (name, gross price, VAT). Unknown products are omitted.</summary>
    Task<IReadOnlyList<PharmacyProduct>> GetProductsAsync(
        Guid pharmacyId,
        IReadOnlyCollection<string> productIds,
        CancellationToken cancellationToken);

    /// <summary>Atomically reserves all items. Repeated calls with the same key return the original result.</summary>
    Task<ReserveItemsResult> ReserveItemsAsync(
        Guid pharmacyId,
        Guid orderReference,
        IReadOnlyList<ReserveItemLine> items,
        string idempotencyKey,
        CancellationToken cancellationToken);

    /// <summary>Hands a paid order over to the pharmacy. Repeated calls with the same key are no-ops.</summary>
    Task<SubmitOrderResult> SubmitOrderAsync(
        Guid pharmacyId,
        Guid orderReference,
        string externalReservationId,
        string idempotencyKey,
        CancellationToken cancellationToken);
}

public sealed record PharmacyInfo(Guid PharmacyId, string Name);

public sealed record PharmacyProduct(string ProductId, string Name, decimal UnitPrice, decimal VatRate, string Currency);

public sealed record ReserveItemLine(string ProductId, int Quantity);

public enum ReserveItemsOutcome
{
    Reserved,
    Rejected,
}

public sealed record ReserveItemsResult(
    ReserveItemsOutcome Outcome,
    string? ExternalReservationId,
    DateTime? ExpiresAt,
    string? RejectionReason)
{
    public static ReserveItemsResult Reserved(string externalReservationId, DateTime expiresAt) =>
        new(ReserveItemsOutcome.Reserved, externalReservationId, expiresAt, null);

    public static ReserveItemsResult Rejected(string reason) =>
        new(ReserveItemsOutcome.Rejected, null, null, reason);
}

/// <summary>A rejection is final (e.g. the reservation is gone); technical failures throw instead.</summary>
public sealed record SubmitOrderResult(string? ExternalOrderId, string? RejectionReason)
{
    public bool IsAccepted => RejectionReason is null;

    public static SubmitOrderResult Accepted(string externalOrderId) => new(externalOrderId, null);

    public static SubmitOrderResult Rejected(string reason) => new(null, reason);
}
