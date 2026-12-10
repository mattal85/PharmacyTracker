namespace PharmacyReservation.BuildingBlocks.Messaging;

public enum ProcessingStatus
{
    Pending,
    Processing,
    Processed,

    /// <summary>Retry limit exceeded or a non-retryable error. Requires operator attention.</summary>
    Failed,
}

/// <summary>Shared processing state of Outbox and WebhookInbox entries (DesignDoc 5.11, 8.2).</summary>
public abstract class ProcessableMessage
{
    private const int MaxErrorLength = 2000;
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

    public Guid Id { get; protected set; }
    public string EventType { get; protected set; } = null!;
    public string Payload { get; protected set; } = null!;
    public ProcessingStatus Status { get; private set; } = ProcessingStatus.Pending;
    public DateTime? ProcessedAt { get; private set; }
    public DateTime? NextAttemptAt { get; private set; }

    /// <summary>
    /// Lease set by the claiming SQL query, so that concurrent workers skip the entry. It is also the concurrency
    /// token: a worker whose lease expired and was taken over cannot save its result.
    /// </summary>
    public DateTime? LockedUntil { get; private set; }

    public int RetryCount { get; private set; }
    public string? LastError { get; private set; }

    public void MarkProcessed(DateTime now)
    {
        Status = ProcessingStatus.Processed;
        ProcessedAt = now;
        LockedUntil = null;
        NextAttemptAt = null;
    }

    /// <summary>Records a transient failure and schedules a retry with exponential backoff.</summary>
    public void RegisterFailedAttempt(string error, DateTime now, int maxRetries)
    {
        RetryCount++;
        LastError = Truncate(error);
        LockedUntil = null;

        if (RetryCount >= maxRetries)
        {
            Status = ProcessingStatus.Failed;
            NextAttemptAt = null;
            return;
        }

        // Capped before building the TimeSpan: 2^40 seconds would already overflow it.
        var backoffSeconds = Math.Min(Math.Pow(2, RetryCount), MaxBackoff.TotalSeconds);
        Status = ProcessingStatus.Pending;
        NextAttemptAt = now + TimeSpan.FromSeconds(backoffSeconds);
    }

    /// <summary>Records a non-retryable failure, e.g. a webhook that fails business validation.</summary>
    public void MarkFailedPermanently(string error)
    {
        Status = ProcessingStatus.Failed;
        LastError = Truncate(error);
        LockedUntil = null;
        NextAttemptAt = null;
    }

    private static string Truncate(string value) => value.Length <= MaxErrorLength ? value : value[..MaxErrorLength];
}
