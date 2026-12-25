using Company.Connector.Activities;
using Elsa.Activities;
using Elsa.Integrations.Sdk.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;

namespace Company.Connector;

public static class ConnectorExtensions
{
    /// <summary>Installs the connector's activities and the services they need.</summary>
    public static IServiceCollection AddConnector(this IServiceCollection services)
    {
        services.AddElsaIntegrationsRuntime();
        return services.AddActivity<Ping>();
    }
}
