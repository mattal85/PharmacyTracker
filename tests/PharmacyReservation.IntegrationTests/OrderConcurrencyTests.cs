using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Persistence;

namespace PharmacyReservation.IntegrationTests;

/// <summary>
/// The payment webhook and the expiry job may change the same PendingPayment order at the same time
/// (DesignDoc 4.4). <c>Order.Version</c> lets only the first save win; the loser's whole transaction is rolled back.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class OrderConcurrencyTests(ApiFactory factory)
{
    private readonly HttpClient _client = factory.CreateClient();

    [Fact]
    public async Task ConcurrentStatusChanges_OnlyFirstSaveWins()
    {
        var placed = await factory.PlaceValidOrderAsync(_client);
        var cancellationToken = TestContext.Current.CancellationToken;

        await using var paymentScope = factory.Services.CreateAsyncScope();
        await using var expiryScope = factory.Services.CreateAsyncScope();
        var paymentDb = paymentScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var expiryDb = expiryScope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Both read the order in the same state (PendingPayment, same Version).
        var paidCopy = await paymentDb.Orders.SingleAsync(o => o.Id == placed.OrderId, cancellationToken);
        var canceledCopy = await expiryDb.Orders.SingleAsync(o => o.Id == placed.OrderId, cancellationToken);
        Assert.Equal(paidCopy.Version, canceledCopy.Version);

        paidCopy.MarkPaid(DateTime.UtcNow);
        canceledCopy.Cancel("Concurrent change", DateTime.UtcNow);

        await paymentDb.SaveChangesAsync(cancellationToken);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => expiryDb.SaveChangesAsync(cancellationToken));

        var stored = await factory.QueryAsync(db => db.Orders.Include(o => o.StatusHistory).AsNoTracking()
            .SingleAsync(o => o.Id == placed.OrderId, cancellationToken));
        Assert.Equal(OrderStatus.Paid, stored.Status);
        Assert.Equal(paidCopy.Version, stored.Version);
        Assert.DoesNotContain(stored.StatusHistory, h => h.NewStatus == OrderStatus.Canceled);
    }
}
