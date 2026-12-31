using Elsa.Connections.Core.Authorization;
using Elsa.Connections.Core.Persistence;

namespace Elsa.Connections.Management.Delete;

internal sealed class DeleteConnection(IConnectionRepository repository, OwnedSecrets ownedSecrets, IConnectionPermissionGate permissionGate)
{
    public async ValueTask<bool> HandleAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        await permissionGate.EnsureManageAsync(tenantId, cancellationToken);
        var document = await repository.FindAsync(tenantId, ConnectionName.Normalize(name), cancellationToken);
        if (document is null)
            return false;

        var incarnationId = document.Definition.IncarnationId;
        do
        {
            foreach (var field in document.Definition.SecretFields.Values)
                await ownedSecrets.DeleteAsync(document.Definition, field, retainedFields: null, excludedConnectionName: document.Definition.Name, cancellationToken);
            await ownedSecrets.DeleteGrantAsync(document.Definition, cancellationToken);
            if (await repository.DeleteAsync(tenantId, document.Definition.Name, document.State.Version, cancellationToken))
                return true;

            // Saved in the meantime, perhaps by a run that stored a new grant. Clean up again.
            document = await repository.FindAsync(tenantId, document.Definition.Name, cancellationToken);
        } while (document?.Definition.IncarnationId == incarnationId);

        // Another request deleted the connection. One that took its name since stays.
        return false;
    }
}
