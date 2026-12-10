using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using PharmacyReservation.BuildingBlocks.Messaging;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Modules.Orders.Features.GetOrder;
using PharmacyReservation.Modules.Orders.Features.PlaceOrder;
using PharmacyReservation.Modules.Payments.Domain;
using PharmacyReservation.Modules.Payments.Integration;
using PharmacyReservation.Modules.Pharmacies;
using PharmacyReservation.Modules.Pharmacies.Integration;
using PharmacyReservation.Persistence;
using Testcontainers.MsSql;

namespace PharmacyReservation.IntegrationTests;

/// <summary>
/// Runs the real API host against SQL Server in a container. The Inbox/Outbox processors,
/// which normally run in the Worker host, are added to the same process, so the tests cover the whole flow.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string WebhookSecret = "integration-tests-webhook-secret-0123456789";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly MsSqlContainer _database = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public FakePharmacyClient Pharmacy => Services.GetRequiredService<FakePharmacyClient>();

    public async ValueTask InitializeAsync() => await _database.StartAsync();

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await _database.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Database"] = _database.GetConnectionString(),
            ["Database:ApplyMigrationsOnStartup"] = "true",
            ["Database:SeedDemoData"] = "true",
            ["Payments:WebhookSecret"] = WebhookSecret,
            ["Integrations:Timeout"] = "00:00:01",
            ["Messaging:PollingInterval"] = "00:00:00.100",
        }));
        builder.ConfigureTestServices(services => services.AddMessageProcessors());
    }

    public async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await query(dbContext);
    }

    public Task<HttpResponseMessage> PlaceOrderAsync(HttpClient client, string idempotencyKey, string productId = "APAP-500-24", int quantity = 2) =>
        PlaceOrderAsync(client, idempotencyKey, OrderRequest(productId, quantity));

    public static Task<HttpResponseMessage> PlaceOrderAsync(HttpClient client, string? idempotencyKey, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/orders") { Content = JsonContent.Create(body, options: Json) };
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public async Task<PlaceOrderResponse> PlaceValidOrderAsync(HttpClient client, string? idempotencyKey = null)
    {
        var response = await PlaceOrderAsync(client, idempotencyKey ?? NewKey());
        response.EnsureSuccessStatusCode();
        var order = await ReadAsync<PlaceOrderResponse>(response);
        Assert.Equal(OrderStatus.PendingPayment, order.Status);
        return order;
    }

    public Task<Payment> GetPaymentAsync(Guid orderId) =>
        QueryAsync(db => db.Payments.AsNoTracking().SingleAsync(p => p.OrderId == orderId));

    public static Task<HttpResponseMessage> SendPaymentWebhookAsync(
        HttpClient client,
        PaymentWebhookPayload payload,
        string secret = WebhookSecret)
    {
        var json = JsonSerializer.Serialize(payload, JsonSerializerOptions.Web);
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/payments")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add(WebhookSignature.HeaderName, WebhookSignature.Compute(json, secret));
        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static PaymentWebhookPayload SucceededWebhook(Payment payment, decimal? amount = null) => new(
        $"EVT-{Guid.NewGuid():N}",
        PaymentWebhookEventTypes.Succeeded,
        payment.ExternalPaymentId!,
        payment.Id,
        amount ?? payment.Amount,
        payment.Currency,
        DateTime.UtcNow);

    public static async Task<OrderDetails?> GetOrderAsync(HttpClient client, Guid orderId, string? trackingToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/orders/{orderId}");
        if (trackingToken is not null)
        {
            request.Headers.Add("X-Tracking-Token", trackingToken);
        }

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        return response.IsSuccessStatusCode ? await ReadAsync<OrderDetails>(response) : null;
    }

    /// <summary>Waits for the background workers to move the order to the expected status.</summary>
    public static async Task<OrderDetails> WaitForStatusAsync(HttpClient client, PlaceOrderResponse order, OrderStatus expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        OrderDetails? details;
        do
        {
            details = await GetOrderAsync(client, order.OrderId, order.TrackingToken);
            if (details?.Status == expected)
            {
                return details;
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        while (DateTime.UtcNow < deadline);

        throw new TimeoutException($"Order {order.OrderId} is {details?.Status}, expected {expected}.");
    }

    /// <summary>Waits for the Inbox processor to finish the webhook.</summary>
    public async Task<WebhookInboxMessage> WaitForInboxStatusAsync(string eventId, ProcessingStatus expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        WebhookInboxMessage? message;
        do
        {
            message = await QueryAsync(db => db.WebhookInbox.AsNoTracking().SingleOrDefaultAsync(m => m.ExternalEventId == eventId));
            if (message?.Status == expected)
            {
                return message;
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        while (DateTime.UtcNow < deadline);

        throw new TimeoutException($"Inbox message {eventId} is {message?.Status}, expected {expected}.");
    }

    public static async Task<T> ReadAsync<T>(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(Json, TestContext.Current.CancellationToken))!;

    public static string NewKey() => $"test-{Guid.NewGuid():N}";

    public static object OrderRequest(string productId = "APAP-500-24", int quantity = 2) => new
    {
        pharmacyId = DemoPharmacy.Id,
        items = new[] { new { productId, quantity } },
        buyer = new { firstName = "Jan", lastName = "Kowalski", email = "jan@example.com", phoneNumber = "+48500100200" },
        recipient = new
        {
            firstName = "Anna",
            lastName = "Kowalska",
            phoneNumber = "+48500100300",
            address = new { street = "Polna", buildingNumber = "5", postalCode = "00-950", city = "Warszawa", countryCode = "PL" },
        },
    };
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "Api";
}
