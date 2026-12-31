using Elsa.Connections.Core.Authorization;
using Elsa.Connections.Core.Persistence;

namespace Elsa.Connections.Management.Delete;

internal sealed class DeleteConnection(IConnectionStore store, OwnedSecrets ownedSecrets, IConnectionPermissionGate permissionGate)
{
    public async ValueTask<bool> HandleAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        await permissionGate.EnsureManageAsync(tenantId, cancellationToken);
        var document = await store.FindAsync(tenantId, ConnectionName.Normalize(name), cancellationToken);
        if (document is null)
            return false;

        while (true)
        {
            foreach (var field in document.Definition.SecretFields.Values)
                await ownedSecrets.DeleteAsync(document.Definition, field, retainedFields: null, excludedConnectionName: document.Definition.Name, cancellationToken);
            await ownedSecrets.DeleteGrantAsync(document.Definition, cancellationToken);
            if (await store.TryDeleteAsync(tenantId, document.Definition.Name, document.GetRevision(), cancellationToken))
                return true;

            // Saved in the meantime, perhaps by a run that stored a new grant. Clean up again.
            var latest = await store.FindAsync(tenantId, document.Definition.Name, cancellationToken);
            // Never delete a replacement. Retry only when the same connection has a newer version.
            if (latest is null || latest.Definition.IncarnationId != document.Definition.IncarnationId || latest.State.Version == document.State.Version)
                return false;

            document = latest;
        }
    }
}
