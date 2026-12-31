using CShells.Lifecycle;
using Elsa.Foundation.Identity.Core.Iam;
using Elsa.Foundation.Identity.ExternalAuthentication.Connections;
using Elsa.Foundation.Identity.ExternalAuthentication.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Elsa.Foundation.Identity.ExternalAuthentication;

/// <summary>Validates deployment policy and optional persistence registration at hosted/shell activation.</summary>
internal sealed class ExternalAuthenticationActivation(IOptions<ExternalAuthenticationOptions> options, IServiceScopeFactory scopes)
    : IShellInitializer, IHostedService
{
    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var configured = options.Value;
        if (configured.RecoveryEvidenceLifetime < TimeSpan.FromMinutes(1) || configured.RecoveryEvidenceLifetime > TimeSpan.FromDays(30) ||
            configured.RecoveryScanLimit is < 1 or > 10000)
            throw new InvalidOperationException("External recovery evidence lifetime must be one minute to thirty days and the local scan bound must be one to ten thousand accounts.");
        _ = ConnectionSelection.Select(configured, new ConnectionCatalog([]));
        if (configured.MappedSessionLifetime < TimeSpan.FromMinutes(1) || configured.MappedSessionLifetime > TimeSpan.FromDays(1))
            throw new InvalidOperationException("MappedSessionLifetime must be one minute to one day.");
        foreach (var mapping in configured.RoleMappings)
        {
            if (new[] { mapping.Connection, mapping.ClaimType, mapping.Value, mapping.RoleId }.Any(string.IsNullOrWhiteSpace))
                throw new InvalidOperationException("Each role mapping needs a Connection, ClaimType, Value and RoleId.");
            if (configured.Connections.All(connection => connection.Key != mapping.Connection))
                throw new InvalidOperationException($"A role mapping names connection '{mapping.Connection}', which is not in the settings of this host.");
            if (configured.AllowedRoleIds.Count > 0 && !configured.AllowedRoleIds.Contains(mapping.RoleId, StringComparer.Ordinal))
                throw new InvalidOperationException($"A role mapping gives role '{mapping.RoleId}', which AllowedRoleIds does not allow.");
        }
        if (configured.AllowDatabaseManagement)
        {
            using var scope = scopes.CreateScope();
            var catalog = scope.ServiceProvider.GetRequiredService<IConnectionCatalogStore>();
            if (catalog is ProviderConnectionCatalog && scope.ServiceProvider.GetService<IRevisionAwareProviderConfigurationStore>() is null)
                throw new InvalidOperationException("Database-managed external connections require a provider-configuration persistence backend or a custom connection catalog.");
        }
        // Schema readiness is owned by the selected persistence feature; do not query tables before its migrations.
        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => InitializeAsync(cancellationToken);
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
