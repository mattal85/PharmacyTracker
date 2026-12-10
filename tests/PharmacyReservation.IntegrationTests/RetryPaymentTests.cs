using System.Net;
using Microsoft.EntityFrameworkCore;
using PharmacyReservation.BuildingBlocks.Messaging;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Modules.Orders.Features.PlaceOrder;
using PharmacyReservation.Modules.Orders.Features.RetryPayment;
using PharmacyReservation.Modules.Payments.Domain;
using PharmacyReservation.Modules.Payments.Integration;

namespace PharmacyReservation.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class RetryPaymentTests(ApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task AfterFailedPayment_PlaceOrderRetryDoesNotChargeAgain_AndRetryEndpointStartsNewAttempt()
    {
        var key = ApiFactory.NewKey();
        var order = await factory.PlaceValidOrderAsync(_client, key);
        await FailPaymentAsync(await factory.GetPaymentAsync(order.OrderId));

        // A retried POST /orders only finishes an interrupted request: no new payment.
        var placeRetry = await ApiFactory.ReadAsync<PlaceOrderResponse>(await factory.PlaceOrderAsync(_client, key));
        Assert.Equal(OrderStatus.PendingPayment, placeRetry.Status);
        Assert.Equal(PaymentState.PreviousAttemptFailed, placeRetry.PaymentState);
        Assert.Null(placeRetry.PaymentUrl);
        Assert.Equal(1, await CountPaymentsAsync(order.OrderId));

        // The explicit retry creates a new attempt; repeating it resumes that attempt.
        var first = await RetryPaymentAsync(order.OrderId, order.TrackingToken);
        var repeated = await RetryPaymentAsync(order.OrderId, order.TrackingToken);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstResult = await ApiFactory.ReadAsync<RetryPaymentResult>(first);
        Assert.Equal(firstResult.PaymentUrl, (await ApiFactory.ReadAsync<RetryPaymentResult>(repeated)).PaymentUrl);
        Assert.NotEqual(order.PaymentUrl, firstResult.PaymentUrl);
        Assert.Equal(2, await CountPaymentsAsync(order.OrderId));

        var newPayment = await factory.QueryAsync(db => db.Payments.AsNoTracking()
            .SingleAsync(p => p.OrderId == order.OrderId && p.Status == PaymentStatus.Pending));
        await ApiFactory.SendPaymentWebhookAsync(_client, ApiFactory.SucceededWebhook(newPayment));
        await ApiFactory.WaitForStatusAsync(_client, order, OrderStatus.SubmittedToPharmacy);
    }

    [Fact]
    public async Task WhilePaymentIsPending_RetryReturnsTheSamePayment()
    {
        var order = await factory.PlaceValidOrderAsync(_client);

        var response = await RetryPaymentAsync(order.OrderId, order.TrackingToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(order.PaymentUrl, (await ApiFactory.ReadAsync<RetryPaymentResult>(response)).PaymentUrl);
        Assert.Equal(1, await CountPaymentsAsync(order.OrderId));
    }

    [Fact]
    public async Task WithoutTrackingToken_Returns404()
    {
        var order = await factory.PlaceValidOrderAsync(_client);

        var response = await RetryPaymentAsync(order.OrderId, trackingToken: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ForPaidOrder_Returns409()
    {
        var order = await factory.PlaceValidOrderAsync(_client);
        await ApiFactory.SendPaymentWebhookAsync(_client, ApiFactory.SucceededWebhook(await factory.GetPaymentAsync(order.OrderId)));
        await ApiFactory.WaitForStatusAsync(_client, order, OrderStatus.SubmittedToPharmacy);

        var response = await RetryPaymentAsync(order.OrderId, order.TrackingToken);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(1, await CountPaymentsAsync(order.OrderId));
    }

    private async Task FailPaymentAsync(Payment payment)
    {
        var webhook = ApiFactory.SucceededWebhook(payment) with { EventType = PaymentWebhookEventTypes.Failed };
        await ApiFactory.SendPaymentWebhookAsync(_client, webhook);
        await factory.WaitForInboxStatusAsync(webhook.EventId, ProcessingStatus.Processed);
    }

    private Task<HttpResponseMessage> RetryPaymentAsync(Guid orderId, string? trackingToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/orders/{orderId}/payments");
        if (trackingToken is not null)
        {
            request.Headers.Add("X-Tracking-Token", trackingToken);
        }

        return _client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private Task<int> CountPaymentsAsync(Guid orderId) =>
        factory.QueryAsync(db => db.Payments.CountAsync(p => p.OrderId == orderId));
}
