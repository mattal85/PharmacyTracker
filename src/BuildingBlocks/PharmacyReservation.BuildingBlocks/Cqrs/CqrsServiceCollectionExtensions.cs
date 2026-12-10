using System.Reflection;
using PharmacyReservation.SharedKernel.Cqrs;

namespace PharmacyReservation.BuildingBlocks.Cqrs;

public static class CqrsServiceCollectionExtensions
{
    /// <summary>
    /// Registers all command and query handlers from the assembly. Each module calls it for its own assembly.
    /// Command handlers are wrapped in <see cref="LoggingCommandHandlerDecorator{TCommand,TResult}"/>.
    /// </summary>
    public static IServiceCollection AddCqrsHandlers(this IServiceCollection services, Assembly assembly)
    {
        var candidates = assembly.GetTypes()
            .Where(type => type is { IsAbstract: false, IsInterface: false, IsGenericTypeDefinition: false });

        foreach (var type in candidates)
        {
            foreach (var handlerInterface in type.GetInterfaces().Where(i => i.IsGenericType))
            {
                var definition = handlerInterface.GetGenericTypeDefinition();

                if (definition == typeof(ICommandHandler<,>))
                {
                    var decoratorType = typeof(LoggingCommandHandlerDecorator<,>)
                        .MakeGenericType(handlerInterface.GetGenericArguments());

                    services.AddScoped(type);
                    services.AddScoped(
                        handlerInterface,
                        provider => ActivatorUtilities.CreateInstance(provider, decoratorType, provider.GetRequiredService(type)));
                }
                else if (definition == typeof(IQueryHandler<,>))
                {
                    services.AddScoped(handlerInterface, type);
                }
            }
        }

        return services;
    }
}
