using Elsa.Connections.Core.Authorization;
using Elsa.Connections.Core.Persistence;

namespace Elsa.Connections.Core.Management.Delete;

internal sealed class DeleteConnection(IConnectionStore store, OwnedSecrets ownedSecrets, IConnectionPermissionGate permissionGate)
{
    public async Task<bool> HandleAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        await permissionGate.EnsureManageAsync(tenantId, cancellationToken);
        var normalizedName = ConnectionName.Normalize(name);
        try
        {
            return await DeleteAsync(tenantId, normalizedName, cancellationToken);
        }
        catch (Exception exception) when (StoreFaults.IsStoreFault(exception))
        {
            throw StoreFaults.Failed(normalizedName, exception);
        }
    }

    private async Task<bool> DeleteAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        var document = await store.FindAsync(tenantId, name, cancellationToken);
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
