using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PharmacyReservation.BuildingBlocks.Messaging;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Modules.Orders.Features.PlaceOrder;
using PharmacyReservation.Modules.Payments.Domain;
using PharmacyReservation.Modules.Payments.Integration;
using PharmacyReservation.Persistence;

namespace PharmacyReservation.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class FailurePathTests(ApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task SuccessAfterFailure_IsKeptForTheOperator()
    {
        var order = await factory.PlaceValidOrderAsync(_client);
        var payment = await factory.GetPaymentAsync(order.OrderId);
        var failed = ApiFactory.SucceededWebhook(payment) with { EventType = PaymentWebhookEventTypes.Failed };
        await ApiFactory.SendPaymentWebhookAsync(_client, failed);
        await factory.WaitForInboxStatusAsync(failed.EventId, ProcessingStatus.Processed);

        var succeeded = ApiFactory.SucceededWebhook(payment);
        await ApiFactory.SendPaymentWebhookAsync(_client, succeeded);

        var inbox = await factory.WaitForInboxStatusAsync(succeeded.EventId, ProcessingStatus.Failed);
        Assert.StartsWith("Payment.SucceededAfterFailure", inbox.LastError);
    }

    [Fact]
    public async Task FailureAfterSuccess_IsIgnored()
    {
        var order = await factory.PlaceValidOrderAsync(_client);
        var payment = await factory.GetPaymentAsync(order.OrderId);
        await ApiFactory.SendPaymentWebhookAsync(_client, ApiFactory.SucceededWebhook(payment));
        await ApiFactory.WaitForStatusAsync(_client, order, OrderStatus.SubmittedToPharmacy);

        var late = ApiFactory.SucceededWebhook(payment) with { EventType = PaymentWebhookEventTypes.Failed };
        await ApiFactory.SendPaymentWebhookAsync(_client, late);

        await factory.WaitForInboxStatusAsync(late.EventId, ProcessingStatus.Processed);
        Assert.Equal(PaymentStatus.Succeeded, (await factory.GetPaymentAsync(order.OrderId)).Status);
    }

    [Fact]
    public async Task PharmacyOutageOnSubmit_IsRetriedUntilItSucceeds()
    {
        var order = await factory.PlaceValidOrderAsync(_client);
        var payment = await factory.GetPaymentAsync(order.OrderId);

        factory.Pharmacy.SimulatedSubmitFailures = 1;
        await ApiFactory.SendPaymentWebhookAsync(_client, ApiFactory.SucceededWebhook(payment));

        await ApiFactory.WaitForStatusAsync(_client, order, OrderStatus.SubmittedToPharmacy);
        var outbox = await factory.QueryAsync(db => db.OutboxMessages.AsNoTracking().SingleAsync(m => m.AggregateId == order.OrderId));
        Assert.Equal(1, outbox.RetryCount);
        Assert.Equal(ProcessingStatus.Processed, outbox.Status);
    }

    [Fact]
    public async Task ExpiredReservation_BlocksNewPayments()
    {
        var key = ApiFactory.NewKey();
        var order = await factory.PlaceValidOrderAsync(_client, key);
        await factory.QueryAsync(db => db.Reservations.Where(r => r.OrderId == order.OrderId)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ExpiresAt, DateTime.UtcNow.AddMinutes(-1))));

        var request = new HttpRequestMessage(HttpMethod.Post, $"/orders/{order.OrderId}/payments");
        request.Headers.Add("X-Tracking-Token", order.TrackingToken);
        var retry = await _client.SendAsync(request, TestContext.Current.CancellationToken);
        var placeRetry = await ApiFactory.ReadAsync<PlaceOrderResponse>(await factory.PlaceOrderAsync(_client, key));

        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.True(placeRetry.ReservationExpired);
        Assert.Null(placeRetry.PaymentUrl);
    }

    [Fact]
    public async Task ExpiredTrackingToken_Returns404()
    {
        var order = await factory.PlaceValidOrderAsync(_client);
        await factory.QueryAsync(db => db.Orders.Where(o => o.Id == order.OrderId)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.TrackingTokenExpiresAt, DateTime.UtcNow.AddMinutes(-1))));

        Assert.Null(await ApiFactory.GetOrderAsync(_client, order.OrderId, order.TrackingToken));
    }

    [Fact]
    public async Task IdempotencyKeysDifferingOnlyInCase_CreateSeparateOrders()
    {
        var key = ApiFactory.NewKey();

        var lower = await factory.PlaceValidOrderAsync(_client, key);
        var upper = await factory.PlaceValidOrderAsync(_client, key.ToUpperInvariant());

        Assert.NotEqual(lower.OrderId, upper.OrderId);
    }

    [Fact]
    public async Task NullItem_Returns400()
    {
        var body = new
        {
            pharmacyId = Modules.Pharmacies.DemoPharmacy.Id,
            items = new object?[] { null },
            buyer = new { firstName = "Jan", lastName = "Kowalski", email = "jan@example.com", phoneNumber = "+48500100200" },
            recipient = new
            {
                firstName = "Anna",
                lastName = "Kowalska",
                phoneNumber = "+48500100300",
                address = new { street = "Polna", buildingNumber = "5", postalCode = "00-950", city = "Warszawa", countryCode = "PL" },
            },
        };

        var response = await ApiFactory.PlaceOrderAsync(_client, ApiFactory.NewKey(), body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task StaleCopyOfPayment_CannotOverwriteANewerResult()
    {
        var order = await factory.PlaceValidOrderAsync(_client);
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();
        var firstDb = first.ServiceProvider.GetRequiredService<AppDbContext>();
        var secondDb = second.ServiceProvider.GetRequiredService<AppDbContext>();
        var succeeded = await firstDb.Payments.SingleAsync(p => p.OrderId == order.OrderId, cancellationToken);
        var failed = await secondDb.Payments.SingleAsync(p => p.OrderId == order.OrderId, cancellationToken);

        succeeded.MarkSucceeded(DateTime.UtcNow);
        failed.MarkFailed("late event", DateTime.UtcNow);

        await firstDb.SaveChangesAsync(cancellationToken);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => secondDb.SaveChangesAsync(cancellationToken));
    }

    [Fact]
    public async Task WorkerThatLostItsLease_CannotSaveTheMessage()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        // Scheduled far ahead, so the running processors leave it alone.
        var message = OutboxMessage.Create(Guid.CreateVersion7(), "LeaseTest", new { }, DateTime.UtcNow);
        message.RegisterFailedAttempt("not yet", DateTime.UtcNow.AddDays(1), maxRetries: 5);
        await factory.QueryAsync(async db =>
        {
            db.OutboxMessages.Add(message);
            return await db.SaveChangesAsync(cancellationToken);
        });

        await using var scope = factory.Services.CreateAsyncScope();
        var slowDb = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var staleCopy = await slowDb.OutboxMessages.SingleAsync(m => m.Id == message.Id, cancellationToken);

        // Another worker takes the entry over, as the claim query does after the lock expires.
        await factory.QueryAsync(db => db.OutboxMessages.Where(m => m.Id == message.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.LockedUntil, DateTime.UtcNow.AddMinutes(1))));

        staleCopy.MarkProcessed(DateTime.UtcNow);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => slowDb.SaveChangesAsync(cancellationToken));
    }
}
