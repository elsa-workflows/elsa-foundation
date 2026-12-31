using Elsa.Connections.Workflows;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Connections.Tests;

internal static class ConnectionsTestComposition
{
    public const string EncryptionKey = "connections-tests-encryption-key";

    public static ServiceProvider CreateProvider(
        IConfiguration? configuration = null,
        bool workflows = false,
        Action<IServiceCollection>? configure = null)
    {
        var config = configuration ?? new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Elsa:Secrets:EncryptionKey"] = EncryptionKey
            })
            .Build();

        if (configuration is not null && string.IsNullOrEmpty(configuration["Elsa:Secrets:EncryptionKey"]))
        {
            config = new ConfigurationBuilder()
                .AddConfiguration(configuration)
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Elsa:Secrets:EncryptionKey"] = EncryptionKey
                })
                .Build();
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSecrets(config);
        services.Configure<SecretsOptions>(options => options.EncryptionKey ??= EncryptionKey);
        Elsa.Connections.ConnectionsServiceCollectionExtensions.AddConnections(services, config);
        if (workflows)
        {
            services.AddConnectionsWorkflows();
            services.AddScoped<WorkflowConnectionAdmission>();
            services.AddKeyedScoped<Func<WorkflowConnectionAdmission, string?>>(typeof(WorkflowConnectionAdmission), (provider, _) =>
            {
                var admission = provider.GetRequiredService<WorkflowConnectionAdmission>();
                return current => ReferenceEquals(current, admission) ? "actexec-1" : null;
            });
        }
        services.Replace(ServiceDescriptor.Scoped<ISecretCaller, TestSecretCaller>());
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private sealed class TestSecretCaller : ISecretCaller
    {
        public string ActorId => "connection-test";

        public Task<OperationAuthorization> AuthorizeAsync(string permission, string tenantId, string? normalizedName, CancellationToken cancellationToken) =>
            Task.FromResult(OperationAuthorization.Granted);
    }
}
