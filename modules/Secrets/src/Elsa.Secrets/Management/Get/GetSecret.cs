using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;

namespace Elsa.Secrets.Management.Get;

internal sealed class GetSecret(ISecretRecordStore recordStore, ISecretNameValidator nameValidator, TimeProvider timeProvider)
{
    public async ValueTask<SecretMetadata?> HandleAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        var secret = await recordStore.FindAsync(tenantId, nameValidator.Normalize(name), cancellationToken);
        return secret is { Status: not SecretStatus.Deleted } ? secret.ToMetadata(timeProvider.GetUtcNow()) : null;
    }
}
