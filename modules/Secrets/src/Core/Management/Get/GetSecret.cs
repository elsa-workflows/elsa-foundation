using Elsa.Secrets.Core.Persistence;

namespace Elsa.Secrets.Core.Management.Get;

internal sealed class GetSecret(ISecretRecordStore recordStore, ISecretNameValidator nameValidator, TimeProvider timeProvider)
{
    public async Task<SecretMetadata?> HandleAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        var record = await recordStore.FindWithRevisionAsync(tenantId, nameValidator.Normalize(name), cancellationToken);
        return record is { Secret.Status: not SecretStatus.Deleted }
            ? record.Secret.ToMetadata(timeProvider.GetUtcNow(), record.Revision)
            : null;
    }
}
