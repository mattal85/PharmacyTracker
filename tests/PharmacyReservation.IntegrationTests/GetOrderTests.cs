using System.Net;

namespace PharmacyReservation.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class GetOrderTests(ApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task WithTrackingToken_ReturnsOrderDetails()
    {
        var order = await factory.PlaceValidOrderAsync(_client);

        var details = await ApiFactory.GetOrderAsync(_client, order.OrderId, order.TrackingToken);

        Assert.NotNull(details);
        Assert.Equal(order.TotalAmount, details.TotalAmount);
        var item = Assert.Single(details.Items);
        Assert.Equal("APAP-500-24", item.ProductId);
        Assert.Equal(item.UnitPrice * item.Quantity, item.LineTotal);
        Assert.Equal(DateTimeKind.Utc, details.CreatedAt.Kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong-token")]
    public async Task WithoutValidToken_Returns404(string? trackingToken)
    {
        var order = await factory.PlaceValidOrderAsync(_client);
        var request = new HttpRequestMessage(HttpMethod.Get, $"/orders/{order.OrderId}");
        if (trackingToken is not null)
        {
            request.Headers.Add("X-Tracking-Token", trackingToken);
        }

        var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task TokenOfAnotherOrder_Returns404()
    {
        var order = await factory.PlaceValidOrderAsync(_client);
        var otherOrder = await factory.PlaceValidOrderAsync(_client);

        Assert.Null(await ApiFactory.GetOrderAsync(_client, order.OrderId, otherOrder.TrackingToken));
    }
}
