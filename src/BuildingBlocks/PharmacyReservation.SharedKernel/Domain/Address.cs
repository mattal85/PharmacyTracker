namespace PharmacyReservation.SharedKernel.Domain;

/// <summary>Address value object (DesignDoc 5.4.1).</summary>
public sealed record Address
{
    public required string Street { get; init; }
    public required string BuildingNumber { get; init; }
    public string? ApartmentNumber { get; init; }
    public required string PostalCode { get; init; }
    public required string City { get; init; }
    public required string CountryCode { get; init; }
}
