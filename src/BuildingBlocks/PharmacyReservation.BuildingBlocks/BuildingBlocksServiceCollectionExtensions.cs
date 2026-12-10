using Microsoft.Extensions.DependencyInjection.Extensions;
using PharmacyReservation.BuildingBlocks.Integrations;

namespace PharmacyReservation.BuildingBlocks;

public static class BuildingBlocksServiceCollectionExtensions
{
    /// <summary>Registers infrastructure used by every module, regardless of the host.</summary>
    public static IServiceCollection AddBuildingBlocks(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<IntegrationOptions>().Bind(configuration.GetSection(IntegrationOptions.SectionName));
        return services;
    }
}
