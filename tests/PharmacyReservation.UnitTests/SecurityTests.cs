using Microsoft.Extensions.Options;
using PharmacyReservation.Modules.Orders;
using PharmacyReservation.Modules.Payments.Integration;

namespace PharmacyReservation.UnitTests;

public sealed class WebhookSignatureTests
{
    private const string Secret = "unit-test-webhook-secret-0123456789abcdef";
    private const string Payload = """{"eventId":"EVT-1","amount":40.97}""";

    [Fact]
    public void IsValid_ForSignatureComputedWithSameSecret()
    {
        var signature = WebhookSignature.Compute(Payload, Secret);

        Assert.StartsWith("sha256=", signature);
        Assert.True(WebhookSignature.IsValid(Payload, signature, Secret));
    }

    [Fact]
    public void IsInvalid_WhenPayloadWasTampered()
    {
        var signature = WebhookSignature.Compute(Payload, Secret);

        Assert.False(WebhookSignature.IsValid(Payload.Replace("40.97", "0.01"), signature, Secret));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sha256=deadbeef")]
    public void IsInvalid_ForMissingOrWrongSignature(string? signature)
    {
        Assert.False(WebhookSignature.IsValid(Payload, signature, Secret));
    }

    [Fact]
    public void IsInvalid_WhenSignedWithDifferentSecret()
    {
        var signature = WebhookSignature.Compute(Payload, "another-secret-another-secret-another");

        Assert.False(WebhookSignature.IsValid(Payload, signature, Secret));
    }
}

public sealed class TrackingTokenServiceTests
{
    private readonly TrackingTokenService _service = new(Options.Create(new TrackingTokenOptions
    {
        Secret = "unit-test-tracking-secret-0123456789abcdef",
    }));

    [Fact]
    public void Generate_IsDeterministic_SoRetriedRequestGetsSameToken()
    {
        var orderId = Guid.CreateVersion7();

        Assert.Equal(_service.Generate(orderId, "key-1"), _service.Generate(orderId, "key-1"));
    }

    [Fact]
    public void Generate_DiffersPerOrderAndKey()
    {
        var orderId = Guid.CreateVersion7();

        Assert.NotEqual(_service.Generate(orderId, "key-1"), _service.Generate(orderId, "key-2"));
        Assert.NotEqual(_service.Generate(orderId, "key-1"), _service.Generate(Guid.CreateVersion7(), "key-1"));
    }

    [Fact]
    public void Matches_OnlyTheOriginalToken()
    {
        var token = _service.Generate(Guid.CreateVersion7(), "key-1");
        var hash = TrackingTokenService.Hash(token);

        Assert.True(TrackingTokenService.Matches(token, hash));
        Assert.False(TrackingTokenService.Matches(token + "x", hash));
        Assert.False(TrackingTokenService.Matches(null, hash));
        Assert.NotEqual(token, hash);
    }
}
