using System.Net;
using Microsoft.EntityFrameworkCore;
using PharmacyReservation.BuildingBlocks.Messaging;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Modules.Payments;
using PharmacyReservation.Modules.Payments.Domain;
using PharmacyReservation.Modules.Payments.Integration;

namespace PharmacyReservation.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class PaymentWebhookTests(ApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task SucceededPayment_MarksOrderPaid_AndOutboxSubmitsItToPharmacy()
    {
        var order = await factory.PlaceValidOrderAsync(_client);
        var payment = await factory.GetPaymentAsync(order.OrderId);

        var response = await ApiFactory.SendPaymentWebhookAsync(_client, ApiFactory.SucceededWebhook(payment));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var details = await ApiFactory.WaitForStatusAsync(_client, order, OrderStatus.SubmittedToPharmacy);
        Assert.Equal(
            [OrderStatus.Reserving, OrderStatus.PendingPayment, OrderStatus.Paid, OrderStatus.SubmittedToPharmacy],
            details.StatusHistory.Select(h => h.To));
        Assert.Equal(PaymentStatus.Succeeded, (await factory.GetPaymentAsync(order.OrderId)).Status);

        var outbox = await factory.QueryAsync(db => db.OutboxMessages.AsNoTracking()
            .SingleAsync(m => m.AggregateId == order.OrderId, TestContext.Current.CancellationToken));
        Assert.Equal(ProcessingStatus.Processed, outbox.Status);
    }

    [Fact]
    public async Task DuplicateWebhook_IsStoredAndProcessedOnce()
    {
        var order = await factory.PlaceValidOrderAsync(_client);
        var webhook = ApiFactory.SucceededWebhook(await factory.GetPaymentAsync(order.OrderId));

        var first = await ApiFactory.SendPaymentWebhookAsync(_client, webhook);
        var second = await ApiFactory.SendPaymentWebhookAsync(_client, webhook);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var details = await ApiFactory.WaitForStatusAsync(_client, order, OrderStatus.SubmittedToPharmacy);
        Assert.Single(details.StatusHistory, h => h.To == OrderStatus.Paid);
        Assert.Equal(1, await factory.QueryAsync(db => db.WebhookInbox.CountAsync(
            m => m.Source == PaymentsModule.WebhookSource && m.ExternalEventId == webhook.EventId)));
    }

    [Fact]
    public async Task InvalidSignature_Returns401AndIsNotStored()
    {
        var order = await factory.PlaceValidOrderAsync(_client);
        var webhook = ApiFactory.SucceededWebhook(await factory.GetPaymentAsync(order.OrderId));

        var response = await ApiFactory.SendPaymentWebhookAsync(_client, webhook, secret: "attacker-secret-attacker-secret-attacker");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(await factory.QueryAsync(db => db.WebhookInbox.AnyAsync(m => m.ExternalEventId == webhook.EventId)));
    }

    [Fact]
    public async Task AmountMismatch_IsRejected_AndOrderStaysPendingPayment()
    {
        var order = await factory.PlaceValidOrderAsync(_client);
        var payment = await factory.GetPaymentAsync(order.OrderId);
        var webhook = ApiFactory.SucceededWebhook(payment, amount: payment.Amount - 10m);

        await ApiFactory.SendPaymentWebhookAsync(_client, webhook);

        var inbox = await factory.WaitForInboxStatusAsync(webhook.EventId, ProcessingStatus.Failed);
        Assert.StartsWith("Payment.AmountMismatch", inbox.LastError);
        Assert.Equal(PaymentStatus.Pending, (await factory.GetPaymentAsync(order.OrderId)).Status);
        Assert.Equal(OrderStatus.PendingPayment, (await ApiFactory.GetOrderAsync(_client, order.OrderId, order.TrackingToken))!.Status);
    }

    [Fact]
    public async Task FailedPayment_KeepsOrderPendingPayment()
    {
        var order = await factory.PlaceValidOrderAsync(_client);
        var payment = await factory.GetPaymentAsync(order.OrderId);
        var webhook = ApiFactory.SucceededWebhook(payment) with { EventType = PaymentWebhookEventTypes.Failed };

        await ApiFactory.SendPaymentWebhookAsync(_client, webhook);

        await factory.WaitForInboxStatusAsync(webhook.EventId, ProcessingStatus.Processed);
        Assert.Equal(PaymentStatus.Failed, (await factory.GetPaymentAsync(order.OrderId)).Status);
        Assert.Equal(OrderStatus.PendingPayment, (await ApiFactory.GetOrderAsync(_client, order.OrderId, order.TrackingToken))!.Status);
    }

    [Fact]
    public async Task DevEndpoint_SimulatesProviderAndCompletesPayment()
    {
        var order = await factory.PlaceValidOrderAsync(_client);
        var externalPaymentId = order.PaymentUrl!.Split('/')[^1];

        var response = await _client.PostAsync($"/dev/payments/{externalPaymentId}/complete", null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await ApiFactory.WaitForStatusAsync(_client, order, OrderStatus.SubmittedToPharmacy);
    }
}
