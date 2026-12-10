using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace PharmacyReservation.BuildingBlocks.Messaging;

internal static class MessagingSchema
{
    public const string Name = "messaging";
    public const string OutboxTable = "OutboxMessages";
    public const string InboxTable = "WebhookInbox";

    public static void ConfigureProcessingState<T>(EntityTypeBuilder<T> builder)
        where T : ProcessableMessage
    {
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.EventType).HasMaxLength(100);
        builder.Property(m => m.Payload).HasColumnType("nvarchar(max)");
        builder.Property(m => m.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(m => m.LastError).HasMaxLength(2000);
        builder.Property(m => m.LockedUntil).IsConcurrencyToken();
        builder.HasIndex(m => new { m.Status, m.NextAttemptAt });
    }
}

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable(MessagingSchema.OutboxTable, MessagingSchema.Name);
        MessagingSchema.ConfigureProcessingState(builder);
        builder.Property(m => m.TraceId).HasMaxLength(64);
    }
}

internal sealed class WebhookInboxMessageConfiguration : IEntityTypeConfiguration<WebhookInboxMessage>
{
    public void Configure(EntityTypeBuilder<WebhookInboxMessage> builder)
    {
        builder.ToTable(MessagingSchema.InboxTable, MessagingSchema.Name);
        MessagingSchema.ConfigureProcessingState(builder);
        builder.Property(m => m.Source).HasMaxLength(50);
        // Binary collation: event ids that differ only in letter case are different events.
        builder.Property(m => m.ExternalEventId).HasMaxLength(200).UseCollation("Latin1_General_100_BIN2");

        // Composite unique key: the same event delivered twice is stored once (DesignDoc 5.11.2).
        builder.HasIndex(m => new { m.Source, m.ExternalEventId }).IsUnique();
    }
}

/// <summary>Typed access to the messaging tables through the shared unit of work.</summary>
public static class MessagingDbContextExtensions
{
    public static DbSet<OutboxMessage> OutboxMessages(this DbContext dbContext) => dbContext.Set<OutboxMessage>();

    public static DbSet<WebhookInboxMessage> WebhookInbox(this DbContext dbContext) => dbContext.Set<WebhookInboxMessage>();
}
