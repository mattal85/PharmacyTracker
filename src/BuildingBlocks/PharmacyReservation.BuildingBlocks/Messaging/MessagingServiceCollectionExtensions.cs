using PharmacyReservation.SharedKernel.Cqrs;

namespace PharmacyReservation.BuildingBlocks.Messaging;

public static class MessagingServiceCollectionExtensions
{
    /// <summary>
    /// Runs the Inbox and Outbox processors in the current host. Only the Worker host calls it;
    /// modules register their handlers with <see cref="AddInboxHandler{TCommand}"/> and <see cref="AddOutboxHandler{TCommand}"/>.
    /// </summary>
    public static IServiceCollection AddMessageProcessors(this IServiceCollection services)
    {
        services.AddOptions<MessagingOptions>().BindConfiguration(MessagingOptions.SectionName);
        services.AddHostedService<InboxProcessor>();
        services.AddHostedService<OutboxProcessor>();
        return services;
    }

    /// <summary>Routes WebhookInbox entries from <paramref name="source"/> to a command handler.</summary>
    public static IServiceCollection AddInboxHandler<TCommand>(
        this IServiceCollection services,
        string source,
        Func<Guid, TCommand> createCommand)
        where TCommand : ICommand<Unit> =>
        services.AddKeyedScoped<IMessageHandler>(
            InboxProcessor.HandlerKey(source),
            (provider, _) => new CommandMessageHandler<TCommand>(
                provider.GetRequiredService<ICommandHandler<TCommand, Unit>>(),
                createCommand));

    /// <summary>Routes Outbox entries of <paramref name="eventType"/> to a command handler.</summary>
    public static IServiceCollection AddOutboxHandler<TCommand>(
        this IServiceCollection services,
        string eventType,
        Func<Guid, TCommand> createCommand)
        where TCommand : ICommand<Unit> =>
        services.AddKeyedScoped<IMessageHandler>(
            OutboxProcessor.HandlerKey(eventType),
            (provider, _) => new CommandMessageHandler<TCommand>(
                provider.GetRequiredService<ICommandHandler<TCommand, Unit>>(),
                createCommand));

    private sealed class CommandMessageHandler<TCommand>(
        ICommandHandler<TCommand, Unit> handler,
        Func<Guid, TCommand> createCommand) : IMessageHandler
        where TCommand : ICommand<Unit>
    {
        public Task<Result<Unit>> HandleAsync(Guid messageId, CancellationToken cancellationToken) =>
            handler.HandleAsync(createCommand(messageId), cancellationToken);
    }
}
