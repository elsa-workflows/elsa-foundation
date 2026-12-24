using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Stores;

namespace Elsa.Secrets.Management.Delete;

internal sealed class DeleteSecret(SecretEditor editor, ISecretStoreRegistry storeRegistry)
{
    public async ValueTask<bool> HandleAsync(string tenantId, string name, CancellationToken cancellationToken) =>
        await editor.TryEditAsync(tenantId, name, "delete", async secret =>
        {
            await storeRegistry.Get(secret.StoreName).DeleteAsync(new SecretDeleteContext(secret), cancellationToken);
            secret.Status = SecretStatus.Deleted;
        }, cancellationToken) is not null;
}
