using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Attention.Core;

/// <summary>Registers aggregation without an HTTP or shell host.</summary>
public static class AttentionCoreServiceCollectionExtensions
{
    /// <summary>
    /// The application supplies <see cref="Elsa.Foundation.Identity.Core.Authorization.IPermissionAuthorizationService"/>
    /// and logging, and adds its own <see cref="IAttentionContributor"/> registrations.
    /// </summary>
    public static IServiceCollection AddAttentionCore(this IServiceCollection services)
    {
        services.AddOptions<AttentionOptions>()
            .Validate(options => options.ContributorTimeout > TimeSpan.Zero, "Attention contributor timeout must be positive.")
            .Validate(options => options.MaxItemsPerContributor > 0, "Attention item limit must be positive.")
            .Validate(options => options.MaxDownstreamCallsPerContributor >= 0, "Attention downstream call limit cannot be negative.");
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<AttentionContributorCatalog>();
        services.TryAddScoped<IAttentionAggregationService, AttentionAggregationService>();
        return services;
    }
}
