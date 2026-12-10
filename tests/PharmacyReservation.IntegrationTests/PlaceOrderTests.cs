using System.Net;
using Microsoft.EntityFrameworkCore;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Modules.Orders.Features.PlaceOrder;
using PharmacyReservation.Modules.Pharmacies;
using PharmacyReservation.Modules.Pharmacies.Integration;
using PharmacyReservation.Modules.Reservations.Domain;

namespace PharmacyReservation.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class PlaceOrderTests(ApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task NewOrder_IsReservedAndReturnsPaymentUrl()
    {
        var response = await factory.PlaceOrderAsync(_client, ApiFactory.NewKey(), "APAP-500-24", 2);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var order = await ApiFactory.ReadAsync<PlaceOrderResponse>(response);
        Assert.Equal(OrderStatus.PendingPayment, order.Status);
        Assert.Equal(2 * 12.99m + 14.99m, order.TotalAmount);
        Assert.NotNull(order.PaymentUrl);
        Assert.False(string.IsNullOrEmpty(order.TrackingToken));
        Assert.Equal($"/orders/{order.OrderId}", response.Headers.Location?.OriginalString);

        var reservation = await factory.QueryAsync(db => db.Reservations.Include(r => r.Items).AsNoTracking()
            .SingleAsync(r => r.OrderId == order.OrderId, TestContext.Current.CancellationToken));
        Assert.Equal(ReservationStatus.Confirmed, reservation.Status);
        Assert.All(reservation.Items, item => Assert.Equal(ReservationItemStatus.Reserved, item.Status));
    }

    [Fact]
    public async Task RetryWithSameIdempotencyKey_ReturnsSameOrder()
    {
        var key = ApiFactory.NewKey();

        var first = await ApiFactory.ReadAsync<PlaceOrderResponse>(await factory.PlaceOrderAsync(_client, key));
        var retryResponse = await factory.PlaceOrderAsync(_client, key);
        var retry = await ApiFactory.ReadAsync<PlaceOrderResponse>(retryResponse);

        Assert.Equal(HttpStatusCode.OK, retryResponse.StatusCode);
        Assert.Equal(first.OrderId, retry.OrderId);
        Assert.Equal(first.TrackingToken, retry.TrackingToken);
        Assert.Equal(first.PaymentUrl, retry.PaymentUrl);
        Assert.Equal(1, await factory.QueryAsync(db => db.Payments.CountAsync(p => p.OrderId == first.OrderId)));
    }

    [Fact]
    public async Task RetryWithSameIdempotencyKeyAndDifferentBody_Returns422()
    {
        var key = ApiFactory.NewKey();
        var first = await ApiFactory.ReadAsync<PlaceOrderResponse>(await factory.PlaceOrderAsync(_client, key, quantity: 2));

        var response = await factory.PlaceOrderAsync(_client, key, quantity: 3);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("Order.IdempotencyKeyReused", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, await factory.QueryAsync(db => db.Orders.CountAsync(o => o.IdempotencyKey == key)));
        Assert.Equal(first.TotalAmount, (await ApiFactory.GetOrderAsync(_client, first.OrderId, first.TrackingToken))!.TotalAmount);
    }

    [Fact]
    public async Task ConcurrentRequestsWithSameIdempotencyKey_CreateOneOrder()
    {
        var key = ApiFactory.NewKey();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => factory.PlaceOrderAsync(_client, key)));

        Assert.All(responses, r => Assert.True(r.IsSuccessStatusCode, r.StatusCode.ToString()));
        var orders = await Task.WhenAll(responses.Select(r => ApiFactory.ReadAsync<PlaceOrderResponse>(r)));
        Assert.Single(orders.Select(o => o.OrderId).Distinct());
        Assert.All(orders, o => Assert.Equal(PaymentState.Ready, o.PaymentState));
        Assert.Equal(1, await factory.QueryAsync(db => db.Orders.CountAsync(o => o.IdempotencyKey == key)));
    }

    [Fact]
    public async Task OutOfStockProduct_CancelsOrderWithoutPayment()
    {
        var response = await factory.PlaceOrderAsync(_client, ApiFactory.NewKey(), FakePharmacyClient.OutOfStockProductId, 1);

        var order = await ApiFactory.ReadAsync<PlaceOrderResponse>(response);
        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Null(order.PaymentUrl);
        Assert.Contains("Insufficient stock", order.CancellationReason);
        Assert.Equal(0, await factory.QueryAsync(db => db.Payments.CountAsync(p => p.OrderId == order.OrderId)));
    }

    [Fact]
    public async Task PharmacyTimeout_LeavesOrderReserving_AndRetryCompletesItWithoutDoubleReservation()
    {
        const string productId = "IBUPROM-200-10";
        var key = ApiFactory.NewKey();
        var stockBefore = factory.Pharmacy.GetStock(productId);

        // The pharmacy reserves the items but its response arrives after our 1 s timeout.
        factory.Pharmacy.SimulatedReservationLatency = TimeSpan.FromSeconds(3);
        HttpResponseMessage first;
        try
        {
            first = await factory.PlaceOrderAsync(_client, key, productId, 4);
        }
        finally
        {
            factory.Pharmacy.SimulatedReservationLatency = null;
        }

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(OrderStatus.Reserving, (await ApiFactory.ReadAsync<PlaceOrderResponse>(first)).Status);

        // Retry with the same Idempotency-Key reuses the reservation key, so the pharmacy returns the original reservation.
        var retry = await ApiFactory.ReadAsync<PlaceOrderResponse>(await factory.PlaceOrderAsync(_client, key, productId, 4));

        Assert.Equal(OrderStatus.PendingPayment, retry.Status);
        Assert.Equal(stockBefore - 4, factory.Pharmacy.GetStock(productId));
    }

    [Fact]
    public async Task MissingIdempotencyKey_Returns400()
    {
        var response = await ApiFactory.PlaceOrderAsync(_client, null, ApiFactory.OrderRequest());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task InvalidBody_Returns400ValidationProblem()
    {
        var body = new
        {
            pharmacyId = DemoPharmacy.Id,
            items = Array.Empty<object>(),
            buyer = new { firstName = "Jan", lastName = "Kowalski", email = "not-an-email", phoneNumber = "+48500100200" },
        };

        var response = await ApiFactory.PlaceOrderAsync(_client, ApiFactory.NewKey(), body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Items", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Email", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UnknownProduct_Returns400()
    {
        var response = await factory.PlaceOrderAsync(_client, ApiFactory.NewKey(), "NO-SUCH-PRODUCT", 1);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
