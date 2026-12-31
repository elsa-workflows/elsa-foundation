using Elsa.Agent.Core.ModelClients;
using Elsa.Connections.Core.Types;
using Elsa.Persistence.Core.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Agent.Connections;

/// <summary>Registers a model provider that takes its endpoint and key from a connection.</summary>
public static class AgentModelProviderRegistration
{
    /// <summary>
    /// Adds the provider and the type of its connections. The type is a separate singleton: the provider resolves
    /// connections, so the type registry can't hold the provider itself.
    /// </summary>
    public static IServiceCollection AddAgentModelProvider<TProvider>(this IServiceCollection services, string providerKey, string connectionTypeName)
        where TProvider : AgentConnectionModelProvider
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddPersistenceCore();
        services.AddScoped<TProvider>();
        services.AddScoped<IAgentModelClientFactory>(sp => sp.GetRequiredService<TProvider>());
        services.AddScoped<IAgentModelCapabilitiesSource>(sp => sp.GetRequiredService<TProvider>());
        services.AddSingleton<IConnectionTypeProvider>(new AgentModelConnectionTypeProvider(providerKey, connectionTypeName));
        return services;
    }
}
