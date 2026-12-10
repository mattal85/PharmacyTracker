using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PharmacyReservation.SharedKernel.Cqrs;

namespace PharmacyReservation.BuildingBlocks.Messaging;

public sealed class MessagingOptions
{
    public const string SectionName = "Messaging";

    public TimeSpan PollingInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Attempts for transient failures. With the 5-minute backoff cap, 50 attempts span about 3.5 hours,
    /// so a provider outage does not strand paid orders (DesignDoc 4.3, 8.5).
    /// </summary>
    public int MaxRetries { get; set; } = 50;

    public TimeSpan LockDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Entries processed in parallel per processor, so slow ones do not hold up the rest.</summary>
    public int Concurrency { get; set; } = 4;
}

/// <summary>
/// Handles a single Inbox/Outbox entry. The handler loads the entry by id, applies the business change,
/// marks the entry as processed and saves everything in one transaction.
/// A failed <see cref="Result{T}"/> means a non-retryable error; an exception means a retryable one.
/// </summary>
public interface IMessageHandler
{
    Task<Result<Unit>> HandleAsync(Guid messageId, CancellationToken cancellationToken);
}

/// <summary>
/// Polls a message table and processes entries at least once. Entries are claimed with
/// <c>UPDLOCK, READPAST</c>, so multiple worker instances can run in parallel (DesignDoc 8.2).
/// </summary>
internal abstract class MessageProcessor<TMessage>(
    IServiceScopeFactory scopeFactory,
    IOptions<MessagingOptions> options,
    TimeProvider timeProvider,
    ILogger logger) : BackgroundService
    where TMessage : ProcessableMessage
{
    private readonly MessagingOptions _options = options.Value;

    protected abstract string Table { get; }

    protected abstract string GetHandlerKey(TMessage message);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(Enumerable.Range(0, Math.Max(1, _options.Concurrency)).Select(_ => PollAsync(stoppingToken)));

    // Each loop claims and processes one entry at a time, in its own DI scope.
    private async Task PollAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.PollingInterval, timeProvider);

        try
        {
            do
            {
                try
                {
                    while (await ProcessNextAsync(stoppingToken))
                    {
                    }
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(exception, "Processing of {Table} failed", Table);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is shutting down.
        }
    }

    /// <summary>
    /// Claims and processes one entry. Claiming one at a time keeps the lease fresh: an entry never waits
    /// behind slow ones while its lock runs out and another worker takes it over.
    /// </summary>
    private async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        var lease = Now + _options.LockDuration;
        List<Guid> claimedIds;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
            claimedIds = await ClaimAsync(dbContext, lease, cancellationToken);
        }

        if (claimedIds.Count == 0)
        {
            return false;
        }

        await ProcessAsync(claimedIds[0], lease, cancellationToken);
        return true;
    }

    private Task<List<Guid>> ClaimAsync(DbContext dbContext, DateTime lease, CancellationToken cancellationToken)
    {
        var sql = $"""
            UPDATE TOP (1) {Table} WITH (UPDLOCK, READPAST, ROWLOCK)
            SET Status = @processing, LockedUntil = @lockedUntil
            OUTPUT inserted.Id AS Value
            WHERE (Status = @pending AND (NextAttemptAt IS NULL OR NextAttemptAt <= @now))
               OR (Status = @processing AND LockedUntil < @now)
            """;

        // datetime2 keeps the full precision, so the stored lease equals the one compared later.
        return dbContext.Database
            .SqlQueryRaw<Guid>(
                sql,
                new SqlParameter("@processing", nameof(ProcessingStatus.Processing)),
                new SqlParameter("@pending", nameof(ProcessingStatus.Pending)),
                new SqlParameter("@lockedUntil", SqlDbType.DateTime2) { Value = lease },
                new SqlParameter("@now", SqlDbType.DateTime2) { Value = Now })
            .ToListAsync(cancellationToken);
    }

    private async Task ProcessAsync(Guid messageId, DateTime lease, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
            var message = await dbContext.Set<TMessage>().SingleAsync(m => m.Id == messageId, cancellationToken);
            if (!Owns(message, lease))
            {
                return;
            }

            var handlerKey = GetHandlerKey(message);
            var handler = scope.ServiceProvider.GetKeyedService<IMessageHandler>(handlerKey);
            var result = handler is null
                ? Error.Failure("Messaging.NoHandler", $"No handler registered for '{handlerKey}'.")
                : await handler.HandleAsync(messageId, cancellationToken);

            if (!result.IsSuccess)
            {
                logger.LogError(
                    "{MessageType} {MessageId} rejected and needs operator attention: {ErrorCode} {ErrorMessage}",
                    typeof(TMessage).Name,
                    messageId,
                    result.Error.Code,
                    result.Error.Message);

                await UpdateAsync(
                    messageId,
                    lease,
                    m => m.MarkFailedPermanently($"{result.Error.Code}: {result.Error.Message}"),
                    cancellationToken);
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "{MessageType} {MessageId} failed", typeof(TMessage).Name, messageId);
            await UpdateAsync(
                messageId,
                lease,
                m =>
                {
                    m.RegisterFailedAttempt(exception.Message, Now, _options.MaxRetries);
                    if (m.Status == ProcessingStatus.Failed)
                    {
                        logger.LogError(
                            exception,
                            "{MessageType} {MessageId} failed {Attempts} times and needs operator attention",
                            typeof(TMessage).Name,
                            messageId,
                            m.RetryCount);
                    }
                },
                cancellationToken);
        }
    }

    // A fresh scope discards any changes the failed handler may have staged.
    private async Task UpdateAsync(Guid messageId, DateTime lease, Action<TMessage> update, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        var message = await dbContext.Set<TMessage>().SingleAsync(m => m.Id == messageId, cancellationToken);

        // Another worker took the entry over (or already finished it): its result stands.
        if (!Owns(message, lease))
        {
            return;
        }

        update(message);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            logger.LogInformation("{MessageType} {MessageId} was taken over by another worker", typeof(TMessage).Name, messageId);
        }
    }

    private static bool Owns(TMessage message, DateTime lease) =>
        message.Status == ProcessingStatus.Processing && message.LockedUntil == lease;

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;
}

internal sealed class InboxProcessor(
    IServiceScopeFactory scopeFactory,
    IOptions<MessagingOptions> options,
    TimeProvider timeProvider,
    ILogger<InboxProcessor> logger)
    : MessageProcessor<WebhookInboxMessage>(scopeFactory, options, timeProvider, logger)
{
    public static string HandlerKey(string source) => $"inbox:{source}";

    protected override string Table => $"[{MessagingSchema.Name}].[{MessagingSchema.InboxTable}]";

    protected override string GetHandlerKey(WebhookInboxMessage message) => HandlerKey(message.Source);
}

internal sealed class OutboxProcessor(
    IServiceScopeFactory scopeFactory,
    IOptions<MessagingOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxProcessor> logger)
    : MessageProcessor<OutboxMessage>(scopeFactory, options, timeProvider, logger)
{
    public static string HandlerKey(string eventType) => $"outbox:{eventType}";

    protected override string Table => $"[{MessagingSchema.Name}].[{MessagingSchema.OutboxTable}]";

    protected override string GetHandlerKey(OutboxMessage message) => HandlerKey(message.EventType);
}
