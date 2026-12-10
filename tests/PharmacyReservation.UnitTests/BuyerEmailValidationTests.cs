using System.ComponentModel.DataAnnotations;
using PharmacyReservation.Modules.Orders.Features.PlaceOrder;

namespace PharmacyReservation.UnitTests;

public sealed class BuyerEmailValidationTests
{
    [Theory]
    [InlineData("jan@example.com")]
    [InlineData("jan.kowalski+apteka@poczta.example.pl")]
    [InlineData("o'connor@example.ie")]
    [InlineData("jan@żółw.pl")]
    public void ValidAddress_IsAccepted(string email) => Assert.Empty(Validate(email));

    [Theory]
    [InlineData("")]
    [InlineData("not-an-email")]
    [InlineData("jan@localhost")]
    [InlineData("jan@@example.com")]
    [InlineData("jan kowalski@example.com")]
    [InlineData(" jan@example.com")]
    [InlineData(".jan@example.com")]
    [InlineData("jan..kowalski@example.com")]
    [InlineData("jan@example..com")]
    [InlineData("jan@-example.com")]
    [InlineData("jan@example.c")]
    [InlineData("jan@example.com,anna@example.com")]
    public void InvalidAddress_IsRejected(string email) => Assert.NotEmpty(Validate(email));

    private static List<ValidationResult> Validate(string email)
    {
        var buyer = new BuyerRequest { FirstName = "Jan", LastName = "Kowalski", Email = email, PhoneNumber = "+48500100200" };
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(buyer, new ValidationContext(buyer), results, validateAllProperties: true);
        return results;
    }
}
