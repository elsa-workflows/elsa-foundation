using Elsa.Connections.Core;
using Elsa.Connections.Core.Authorization;
using Elsa.Connections.Core.Persistence;

namespace Elsa.Connections.Management.Revoke;

internal sealed class RevokeConnection(IConnectionStore store, IConnectionPermissionGate permissionGate, TimeProvider timeProvider)
{
    public async Task<ConnectionMetadata?> HandleAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        await permissionGate.EnsureManageAsync(tenantId, cancellationToken);
        var document = await store.FindByNameAsync(tenantId, ConnectionName.Normalize(name), cancellationToken);
        if (document is null)
            return null;

        document.State.Status = ConnectionStatuses.Revoked;
        document.State.UpdatedAt = timeProvider.GetUtcNow();
        await store.SaveStateAsync(document, cancellationToken);
        return document.ToMetadata();
    }
}
