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

        foreach (var field in document.Definition.SecretFields.Values)
            await ownedSecrets.DeleteAsync(document.Definition, field, retainedFields: null, excludedConnectionName: document.Definition.Name, cancellationToken);
        return await repository.DeleteAsync(tenantId, document.Definition.Name, cancellationToken);
    }
}
