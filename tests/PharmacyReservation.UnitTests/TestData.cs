using PharmacyReservation.SharedKernel.Domain;
using PharmacyReservation.Modules.Orders.Domain;

namespace PharmacyReservation.UnitTests;

internal static class TestData
{
    public static readonly DateTime Now = new(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);

    public static Order NewOrder(params OrderLine[] lines) => Order.Create(
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        customerId: null,
        idempotencyKey: "key-1",
        requestHash: "REQUEST-HASH",
        lines.Length > 0 ? lines : [new OrderLine("APAP", "Apap", 12.99m, 0.08m, 2)],
        deliveryFee: 14.99m,
        currency: "PLN",
        PersonalData(),
        trackingTokenHash: "HASH",
        trackingTokenExpiresAt: Now.AddDays(30),
        Now);

    public static OrderPersonalData PersonalData() => new()
    {
        Buyer = new CustomerDetails { FirstName = "Jan", LastName = "Kowalski", Email = "jan@example.com", PhoneNumber = "+48500100200" },
        Recipient = new DeliveryDetails
        {
            FirstName = "Anna",
            LastName = "Kowalska",
            PhoneNumber = "+48500100300",
            Address = new Address { Street = "Polna", BuildingNumber = "5", PostalCode = "00-950", City = "Warszawa", CountryCode = "PL" },
        },
    };
}
