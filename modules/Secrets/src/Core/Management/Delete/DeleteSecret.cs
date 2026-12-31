using Elsa.Secrets.Core.Stores;

namespace Elsa.Secrets.Core.Management.Delete;

internal sealed class DeleteSecret(SecretEditor editor, ISecretStoreRegistry storeRegistry)
{
    public async Task<bool> HandleAsync(string tenantId, string name, string? expectedOwnerId, CancellationToken cancellationToken) =>
        await editor.TryEditAsync(tenantId, name, "delete", async secret =>
        {
            if (expectedOwnerId is not null && secret.OwnerId != expectedOwnerId)
                throw new SecretNameInUseException(secret.Name);

            await storeRegistry.Get(secret.StoreName).DeleteAsync(new SecretDeleteContext(secret), cancellationToken);
            secret.Status = SecretStatus.Deleted;
        }, cancellationToken) is not null;
}
