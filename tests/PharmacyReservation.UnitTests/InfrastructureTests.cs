using PharmacyReservation.BuildingBlocks.Messaging;
using PharmacyReservation.Modules.Pharmacies.Contracts;
using PharmacyReservation.Modules.Pharmacies.Integration;

namespace PharmacyReservation.UnitTests;

public sealed class FakePharmacyClientTests
{
    private readonly FakePharmacyClient _pharmacy = new(TimeProvider.System);

    [Fact]
    public async Task Reservation_IsAtomic_NothingIsReservedWhenOneItemIsMissing()
    {
        var stockBefore = _pharmacy.GetStock("APAP-500-24");
        var request = new ReserveItemsRequest("DEMO", Guid.CreateVersion7(),
        [
            new ReserveItemLine("APAP-500-24", 2),
            new ReserveItemLine(FakePharmacyClient.OutOfStockProductId, 1),
        ]);

        var result = await _pharmacy.ReserveItemsAsync(request, "key-1", TestContext.Current.CancellationToken);

        Assert.Equal(ReserveItemsOutcome.Rejected, result.Outcome);
        Assert.Equal(stockBefore, _pharmacy.GetStock("APAP-500-24"));
    }

    [Fact]
    public async Task Reservation_IsIdempotent_SameKeyReservesOnce()
    {
        var stockBefore = _pharmacy.GetStock("APAP-500-24");
        var request = new ReserveItemsRequest("DEMO", Guid.CreateVersion7(), [new ReserveItemLine("APAP-500-24", 3)]);

        var first = await _pharmacy.ReserveItemsAsync(request, "key-1", TestContext.Current.CancellationToken);
        var second = await _pharmacy.ReserveItemsAsync(request, "key-1", TestContext.Current.CancellationToken);

        Assert.Equal(ReserveItemsOutcome.Reserved, first.Outcome);
        Assert.Equal(first, second);
        Assert.Equal(stockBefore - 3, _pharmacy.GetStock("APAP-500-24"));
    }
}

public sealed class ProcessableMessageTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void FailedAttempt_SchedulesRetryWithExponentialBackoff()
    {
        var message = NewMessage();

        message.RegisterFailedAttempt("timeout", Now, maxRetries: 5);
        Assert.Equal(Now.AddSeconds(2), message.NextAttemptAt);

        message.RegisterFailedAttempt("timeout", Now, maxRetries: 5);
        Assert.Equal(Now.AddSeconds(4), message.NextAttemptAt);

        Assert.Equal(ProcessingStatus.Pending, message.Status);
        Assert.Equal(2, message.RetryCount);
        Assert.Equal("timeout", message.LastError);
    }

    [Fact]
    public void FailedAttempt_AfterRetryLimit_MarksMessageFailed()
    {
        var message = NewMessage();

        for (var attempt = 0; attempt < 3; attempt++)
        {
            message.RegisterFailedAttempt("timeout", Now, maxRetries: 3);
        }

        Assert.Equal(ProcessingStatus.Failed, message.Status);
        Assert.Null(message.NextAttemptAt);
    }

    [Fact]
    public void ManyFailedAttempts_KeepTheBackoffCappedAtFiveMinutes()
    {
        var message = NewMessage();

        for (var attempt = 0; attempt < 49; attempt++)
        {
            message.RegisterFailedAttempt("timeout", Now, maxRetries: 50);
        }

        Assert.Equal(ProcessingStatus.Pending, message.Status);
        Assert.Equal(Now.AddMinutes(5), message.NextAttemptAt);
    }

    [Fact]
    public void MarkProcessed_ClearsScheduling()
    {
        var message = NewMessage();
        message.RegisterFailedAttempt("timeout", Now, maxRetries: 5);

        message.MarkProcessed(Now);

        Assert.Equal(ProcessingStatus.Processed, message.Status);
        Assert.Equal(Now, message.ProcessedAt);
        Assert.Null(message.NextAttemptAt);
    }

    private static OutboxMessage NewMessage() =>
        OutboxMessage.Create(Guid.CreateVersion7(), "Test", new { Value = 1 }, Now);
}
