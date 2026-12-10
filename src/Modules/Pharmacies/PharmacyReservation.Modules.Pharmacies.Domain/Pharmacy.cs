using PharmacyReservation.SharedKernel.Domain;

namespace PharmacyReservation.Modules.Pharmacies.Domain;

/// <summary>Selects the pharmacy API adapter (DesignDoc 5.2).</summary>
public enum PharmacyProvider
{
    /// <summary>In-memory pharmacy used by the sample. Real providers get their own adapters.</summary>
    Fake,
}

/// <summary>Local representation of a pharmacy. Holds no stock data: the pharmacy API is the source of truth.</summary>
public sealed class Pharmacy
{
    private Pharmacy()
    {
    }

    public Pharmacy(Guid id, string name, PharmacyProvider provider, string externalId, Address pickupAddress)
    {
        Id = id;
        Name = name;
        Provider = provider;
        ExternalId = externalId;
        PickupAddress = pickupAddress;
        IsActive = true;
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = null!;
    public PharmacyProvider Provider { get; private set; }
    public string ExternalId { get; private set; } = null!;
    public Address PickupAddress { get; private set; } = null!;
    public bool IsActive { get; private set; }
}
