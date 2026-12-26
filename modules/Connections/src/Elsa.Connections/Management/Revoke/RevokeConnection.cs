using Elsa.Connections.Core;
using Elsa.Connections.Core.Authorization;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Persistence;

namespace Elsa.Connections.Management.Revoke;

internal sealed class RevokeConnection(IConnectionRepository repository, IConnectionPermissionGate permissionGate, TimeProvider timeProvider)
{
    public async ValueTask<ConnectionMetadata?> HandleAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        await permissionGate.EnsureManageAsync(tenantId, cancellationToken);
        var document = await repository.FindAsync(tenantId, ConnectionName.Normalize(name), cancellationToken);
        if (document is null)
            return null;

        document.State.Status = ConnectionStatuses.Revoked;
        document.State.UpdatedAt = timeProvider.GetUtcNow();
        await repository.SaveAndAdvanceAsync(document, cancellationToken);
        return document.ToMetadata();
    }
}
