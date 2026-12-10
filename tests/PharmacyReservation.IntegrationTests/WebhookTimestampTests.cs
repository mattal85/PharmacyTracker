using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PharmacyReservation.BuildingBlocks.Messaging;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Modules.Orders.Features.PlaceOrder;
using PharmacyReservation.Modules.Payments.Integration;

namespace PharmacyReservation.IntegrationTests;

/// <summary>
/// The payment time decides between submitting and refunding, so the same moment must be read the same way
/// however the provider writes it, and whatever the time zone of the host.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class WebhookTimestampTests(ApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateClient();

    [Theory]
    [InlineData("yyyy-MM-dd'T'HH:mm:ss'Z'", 0)]
    [InlineData("yyyy-MM-dd'T'HH:mm:ss'+00:00'", 0)]
    [InlineData("yyyy-MM-dd'T'HH:mm:ss'+05:00'", 5)]
    [InlineData("yyyy-MM-dd'T'HH:mm:ss'-05:00'", -5)]
    [InlineData("yyyy-MM-dd'T'HH:mm:ss", 0)] // no offset: read as UTC
    public async Task PaymentMadeInTime_IsSubmitted_HoweverTheTimeIsWritten(string format, int offsetHours)
    {
        var order = await factory.PlaceValidOrderAsync(_client);
        var occurredAt = DateTime.UtcNow.AddHours(offsetHours).ToString(format, CultureInfo.InvariantCulture);

        await SendSuccessAsync(order, occurredAt);

        await ApiFactory.WaitForStatusAsync(_client, order, OrderStatus.SubmittedToPharmacy);
    }

    [Fact]
    public async Task LatePayment_ListsExpiredBeforeRefunding()
    {
        var order = await factory.PlaceValidOrderAsync(_client);

        await SendSuccessAsync(order, DateTime.UtcNow.AddHours(1).ToString("O", CultureInfo.InvariantCulture));

        var details = await ApiFactory.WaitForStatusAsync(_client, order, OrderStatus.Refunding);
        Assert.Equal(
            [OrderStatus.Reserving, OrderStatus.PendingPayment, OrderStatus.Expired, OrderStatus.Refunding],
            details.StatusHistory.Select(h => h.To));
    }

    [Fact]
    public async Task SuccessWithoutTime_IsKeptForTheOperator()
    {
        var order = await factory.PlaceValidOrderAsync(_client);

        var eventId = await SendSuccessAsync(order, occurredAt: null);

        var inbox = await factory.WaitForInboxStatusAsync(eventId, ProcessingStatus.Failed);
        Assert.StartsWith("Webhook.MissingTimestamp", inbox.LastError);
    }

    [Theory]
    [InlineData("\"yesterday\"")]
    [InlineData("1767225600")]
    [InlineData("null")]
    public async Task UnreadableTime_IsRejected(string occurredAtJson)
    {
        var order = await factory.PlaceValidOrderAsync(_client);
        var webhook = ApiFactory.SucceededWebhook(await factory.GetPaymentAsync(order.OrderId));
        var body = JsonSerializer.SerializeToNode(webhook, JsonSerializerOptions.Web)!.AsObject();
        body["occurredAt"] = JsonNode.Parse(occurredAtJson);

        var response = await PostSignedAsync(body.ToJsonString());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // Sends raw JSON, so the test controls exactly how the time is written.
    private async Task<string> SendSuccessAsync(PlaceOrderResponse order, string? occurredAt)
    {
        var webhook = ApiFactory.SucceededWebhook(await factory.GetPaymentAsync(order.OrderId));
        var body = JsonSerializer.SerializeToNode(webhook, JsonSerializerOptions.Web)!.AsObject();
        if (occurredAt is null)
        {
            body.Remove("occurredAt");
        }
        else
        {
            body["occurredAt"] = occurredAt;
        }

        (await PostSignedAsync(body.ToJsonString())).EnsureSuccessStatusCode();
        return webhook.EventId;
    }

    private Task<HttpResponseMessage> PostSignedAsync(string json)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/payments")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(WebhookSignature.HeaderName, WebhookSignature.Compute(json, ApiFactory.WebhookSecret));
        return _client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
