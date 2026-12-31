using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;

namespace Elsa.Secrets.Tests.Support;

/// <summary>Pages the supplied rows without applying any filter, so tests can check the caller's response.</summary>
internal sealed class FixedSecretPageStore(IReadOnlyCollection<Secret> secrets) : ISecretRecordStore
{
    public int CallCount { get; private set; }
    public string? TenantId { get; private set; }

    public ValueTask<SecretRecordStorePage> ListPageAsync(
        string tenantId,
        SecretRecordStoreListRequest request,
        CancellationToken cancellationToken = default)
    {
        CallCount++;
        TenantId = tenantId;
        var items = secrets.Skip(request.Skip).Take(request.Take).ToArray();
        return ValueTask.FromResult(new SecretRecordStorePage(items, secrets.Count));
    }

    public ValueTask<Secret?> FindAsync(string tenantId, string normalizedName, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public ValueTask<bool> TryAddAsync(Secret secret, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public ValueTask<SecretRevisionedRecord?> FindWithRevisionAsync(string tenantId, string normalizedName, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public ValueTask<SecretRevisionSaveResult> SaveAsync(Secret secret, string? expectedRevision, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
