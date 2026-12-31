using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core.Management;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Testing;

/// <summary>Only the scope that provisions the connection may manage its inline credentials.</summary>
internal sealed class ConnectionSetupCaller : ISecretCaller
{
    private string? _tenantId;

    public string? ActorId => _tenantId is null ? null : "connection-setup";

    public static IConnectionManager ForTenant(IServiceProvider setup, string tenantId)
    {
        var caller = (ConnectionSetupCaller)setup.GetRequiredService<ISecretCaller>();
        caller._tenantId = tenantId;
        return setup.GetRequiredService<IConnectionManager>();
    }

    public Task<OperationAuthorization> AuthorizeIntegrationAsync(string permission, string integrationPermission,
        string tenantId, string normalizedName, CancellationToken cancellationToken)
    {
        var allowed = _tenantId is not null && _tenantId == tenantId
            && integrationPermission == PermissionKey.NormalizeRequirement(ConnectionsPermissions.Manage)
            && normalizedName.StartsWith("connection:", StringComparison.Ordinal)
            && (permission == PermissionKey.NormalizeRequirement(SecretAdministration.ReadPermission)
                || permission == PermissionKey.NormalizeRequirement(SecretAdministration.WritePermission)
                || permission == PermissionKey.NormalizeRequirement(SecretAdministration.DeletePermission));

        return Task.FromResult(allowed ? OperationAuthorization.Granted : OperationAuthorization.Forbidden);
    }
}
