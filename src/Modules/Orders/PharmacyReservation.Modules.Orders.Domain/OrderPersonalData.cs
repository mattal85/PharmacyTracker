using PharmacyReservation.SharedKernel.Domain;

namespace PharmacyReservation.Modules.Orders.Domain;

/// <summary>
/// Personal data snapshot, stored apart from the order data in the <c>OrderPersonalData</c> table
/// for access control and anonymization (DesignDoc 5.4, 9.1).
/// </summary>
public sealed record OrderPersonalData
{
    public required CustomerDetails Buyer { get; init; }
    public required DeliveryDetails Recipient { get; init; }
    public InvoiceDetails? Invoice { get; init; }
}

public sealed record CustomerDetails
{
    public required string FirstName { get; init; }
    public required string LastName { get; init; }
    public required string Email { get; init; }
    public required string PhoneNumber { get; init; }
}

public sealed record DeliveryDetails
{
    public required string FirstName { get; init; }
    public required string LastName { get; init; }
    public required string PhoneNumber { get; init; }
    public required Address Address { get; init; }
    public string? DeliveryInstructions { get; init; }
}

public enum InvoiceType
{
    Person,
    Company,
}

/// <summary>Invoice for a company (name + tax id) or a private person (first + last name).</summary>
public sealed record InvoiceDetails
{
    public required InvoiceType Type { get; init; }
    public string? FirstName { get; init; }
    public string? LastName { get; init; }
    public string? CompanyName { get; init; }
    public string? TaxIdentificationNumber { get; init; }
    public required Address Address { get; init; }
}
