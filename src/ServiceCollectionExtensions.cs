using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Prism;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers <see cref="IFeatureFlags"/> with an in-memory override store unless one is registered.</summary>
    public static IServiceCollection AddPrism(this IServiceCollection services, Action<PrismOptions>? configure = null)
    {
        var options = services.AddOptions<PrismOptions>();
        if (configure is not null) options.Configure(configure);
        services.TryAddSingleton<IFeatureOverrideStore, InMemoryFeatureOverrideStore>();
        services.TryAddSingleton<IFeatureFlags, FeatureFlags>();
        return services;
    }

    /// <summary>Registers a feature (once per id).</summary>
    public static IServiceCollection AddFeature(this IServiceCollection services, FeatureDefinition feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        ArgumentException.ThrowIfNullOrWhiteSpace(feature.Id);
        return services.AddSingleton(feature);
    }
}
