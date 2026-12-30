using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.PacedCalls.Core;

public static class PacedCallsServiceCollectionExtensions
{
    /// <summary>Adds the default rules. Register your own <see cref="IPacingRule"/> or <see cref="IRetryRule"/> first to replace one.</summary>
    public static IServiceCollection AddPacedCallRules(this IServiceCollection services)
    {
        services.TryAddSingleton<IPacingRule, GradualPacingRule>();
        services.TryAddSingleton<IRetryRule, BackoffRetryRule>();
        return services;
    }
}
