using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PharmacyReservation.SharedKernel.Cqrs;

namespace PharmacyReservation.BuildingBlocks.Messaging;

public sealed class MessagingOptions
{
    public const string SectionName = "Messaging";

    public TimeSpan PollingInterval { get; set; } = TimeSpan.FromSeconds(1);
    public int BatchSize { get; set; } = 20;
    public int MaxRetries { get; set; } = 5;
    public TimeSpan LockDuration { get; set; } = TimeSpan.FromSeconds(30);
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

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.PollingInterval, timeProvider);

        try
        {
            do
            {
                try
                {
                    while (await ProcessBatchAsync(stoppingToken) > 0)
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

    private async Task<int> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        List<Guid> claimedIds;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
            claimedIds = await ClaimAsync(dbContext, cancellationToken);
        }

        foreach (var id in claimedIds)
        {
            await ProcessAsync(id, cancellationToken);
        }

        return claimedIds.Count;
    }

    private Task<List<Guid>> ClaimAsync(DbContext dbContext, CancellationToken cancellationToken)
    {
        var now = Now;
        var sql = $"""
            UPDATE TOP (@batchSize) {Table} WITH (UPDLOCK, READPAST, ROWLOCK)
            SET Status = @processing, LockedUntil = @lockedUntil
            OUTPUT inserted.Id AS Value
            WHERE (Status = @pending AND (NextAttemptAt IS NULL OR NextAttemptAt <= @now))
               OR (Status = @processing AND LockedUntil < @now)
            """;

        return dbContext.Database
            .SqlQueryRaw<Guid>(
                sql,
                new SqlParameter("@batchSize", _options.BatchSize),
                new SqlParameter("@processing", nameof(ProcessingStatus.Processing)),
                new SqlParameter("@pending", nameof(ProcessingStatus.Pending)),
                new SqlParameter("@lockedUntil", now + _options.LockDuration),
                new SqlParameter("@now", now))
            .ToListAsync(cancellationToken);
    }

    private async Task ProcessAsync(Guid messageId, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
            var message = await dbContext.Set<TMessage>().SingleAsync(m => m.Id == messageId, cancellationToken);

            var handlerKey = GetHandlerKey(message);
            var handler = scope.ServiceProvider.GetKeyedService<IMessageHandler>(handlerKey);
            var result = handler is null
                ? Error.Failure("Messaging.NoHandler", $"No handler registered for '{handlerKey}'.")
                : await handler.HandleAsync(messageId, cancellationToken);

            if (!result.IsSuccess)
            {
                logger.LogWarning(
                    "{MessageType} {MessageId} rejected: {ErrorCode} {ErrorMessage}",
                    typeof(TMessage).Name,
                    messageId,
                    result.Error.Code,
                    result.Error.Message);

                await UpdateAsync(messageId, m => m.MarkFailedPermanently($"{result.Error.Code}: {result.Error.Message}"), cancellationToken);
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "{MessageType} {MessageId} failed, retry scheduled", typeof(TMessage).Name, messageId);
            await UpdateAsync(messageId, m => m.RegisterFailedAttempt(exception.Message, Now, _options.MaxRetries), cancellationToken);
        }
    }

    // A fresh scope discards any changes the failed handler may have staged.
    private async Task UpdateAsync(Guid messageId, Action<TMessage> update, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        var message = await dbContext.Set<TMessage>().SingleAsync(m => m.Id == messageId, cancellationToken);
        update(message);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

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
