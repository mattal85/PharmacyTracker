using System.Diagnostics;
using System.Text.Json;

namespace PharmacyReservation.BuildingBlocks.Messaging;

/// <summary>Outgoing operation saved in the same transaction as the business change (Transactional Outbox).</summary>
public sealed class OutboxMessage : ProcessableMessage
{
    private OutboxMessage()
    {
    }

    public Guid AggregateId { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public string? TraceId { get; private set; }

    public static OutboxMessage Create<TPayload>(Guid aggregateId, string eventType, TPayload payload, DateTime now) => new()
    {
        Id = Guid.CreateVersion7(),
        AggregateId = aggregateId,
        EventType = eventType,
        Payload = JsonSerializer.Serialize(payload, JsonSerializerOptions.Web),
        CreatedAt = now,
        TraceId = Activity.Current?.TraceId.ToString(),
    };

    public T ReadPayload<T>() => JsonSerializer.Deserialize<T>(Payload, JsonSerializerOptions.Web)!;
}

/// <summary>Incoming webhook stored after signature verification and processed asynchronously.</summary>
public sealed class WebhookInboxMessage : ProcessableMessage
{
    private WebhookInboxMessage()
    {
    }

    public string Source { get; private set; } = null!;
    public string ExternalEventId { get; private set; } = null!;
    public DateTime ReceivedAt { get; private set; }

    public static WebhookInboxMessage Receive(string source, string externalEventId, string eventType, string payload, DateTime now) => new()
    {
        Id = Guid.CreateVersion7(),
        Source = source,
        ExternalEventId = externalEventId,
        EventType = eventType,
        Payload = payload,
        ReceivedAt = now,
    };
}
