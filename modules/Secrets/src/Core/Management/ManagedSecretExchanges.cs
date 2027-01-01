using Elsa.Secrets.Core.Resolution;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;

namespace Elsa.Secrets.Core.Management;

/// <summary>A single conditional write to a fixed destination. An absent value means create only.</summary>
public sealed class SecretExchange
{
    private readonly Func<Task> _discard;
    private Func<string, CancellationToken, Task<int>>? _complete;

    internal SecretExchange(string? value, int? version, Func<string, CancellationToken, Task<int>> complete, Func<Task> discard)
    {
        Value = value;
        Version = version;
        _complete = complete;
        _discard = discard;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? Value { get; }
    public int? Version { get; }

    public Task<int> CompleteAsync(string value, CancellationToken cancellationToken = default)
    {
        var complete = Interlocked.Exchange(ref _complete, null) ?? throw new InvalidOperationException("The exchange has already completed.");
        return complete(value, cancellationToken);
    }

    /// <summary>
    /// Deletes the destination because its owner no longer exists. A secret that another owner has stored under the name stays.
    /// </summary>
    public Task DiscardAsync() => _discard();

    public override string ToString() => "[redacted secret exchange]";
}

/// <summary>Bind the destination to the persisted callback decision or to the registered runtime field.</summary>
internal sealed class ManagedSecretExchanges(SecretEditor editor, ISecretValueResolver resolver, ISecretStoreRegistry stores,
    SelectedSecretOperations selected, TimeProvider clock)
{
    public async Task<SecretExchange> OpenRuntimeFieldAsync(ManagedSecretField field, string name, string storeName,
        CancellationToken cancellationToken)
    {
        var resolved = await resolver.ResolveOwnedAsync(field.TenantId, name, field.OwnerId, cancellationToken);
        if (!resolved.Succeeded)
        {
            if (resolved.FailureCode != SecretResolutionFailureCode.NotFound)
                throw new SecretResolutionException(resolved.FailureCode);

            // An unowned record also looks absent to a managed reader. Only a free name permits creation.
            if (await selected.Implementation.FindAsync(field.TenantId, name, cancellationToken) is not null)
                throw new SecretNameInUseException(name);

            return Open(field, name, storeName, null, null, null, null);
        }

        // Always pair the payload with its own revision. A second lookup could return a newer writer's version.
        var metadata = resolved.Metadata;
        if (metadata is not { CurrentVersion: > 0, Status: SecretStatus.Active } || string.IsNullOrEmpty(metadata.Id) ||
            metadata.TenantId != field.TenantId || metadata.OwnerId != field.OwnerId || metadata.Name != name ||
            metadata.TypeName != SecretTypeNames.Text || string.IsNullOrEmpty(resolved.Value))
            throw new SecretNameInUseException(name);

        return Open(field, name, metadata.StoreName, metadata.Id, metadata.CurrentVersion, resolved.Value, null);
    }

    public async Task<SecretExchange> ClaimAsync(ManagedSecretField source, string sourceName, int ownerVersion,
        string targetName, CancellationToken cancellationToken)
    {
        string? value = null;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ownerVersion);
        var consumed = await editor.EditAsync(source.TenantId, sourceName, "consume", async record =>
        {
            var secret = record.Secret;
            if (secret.TenantId != source.TenantId || secret.Name != sourceName || secret.OwnerId != source.OwnerId ||
                secret.PendingWrite is not { } write || write.OwnerVersion != ownerVersion || write.TargetName != targetName ||
                (write.TargetId is null) != (write.ExpectedVersion is null) || write.ExpectedVersion is <= 0 ||
                secret.Status != SecretStatus.Active || secret.Versions.Count != 1 ||
                secret.GetLatestActiveVersion(clock.GetUtcNow()) is not { Version: 1, ExpiresAt: not null } ||
                !stores.Get(secret.StoreName).IsRecordBacked)
                throw new SecretNotFoundException();

            var resolved = await resolver.ResolveOwnedAsync(source.TenantId, sourceName, source.OwnerId, cancellationToken);
            if (!resolved.Succeeded || string.IsNullOrEmpty(resolved.Value) || resolved.Metadata is not { } metadata ||
                metadata.Id != secret.Id || metadata.OwnerId != source.OwnerId || metadata.TenantId != source.TenantId ||
                metadata.Name != sourceName)
                throw new SecretNotFoundException();

            value = resolved.Value;
            secret.Status = SecretStatus.Deleted;
        }, cancellationToken, requireAuditDelivery: true);

        var destination = consumed.PendingWrite!;
        // Consume the one-time authorization first. A stale grant must stop the exchange before a provider call.
        var current = await selected.Implementation.FindAsync(source.TenantId, targetName, cancellationToken);
        if (current?.Id != destination.TargetId || current?.CurrentVersion != destination.ExpectedVersion ||
            current is not null && (current.TenantId != source.TenantId || current.OwnerId != source.OwnerId ||
                                    current.Status != SecretStatus.Active))
            throw new SecretNotFoundException();

        return Open(source, targetName, consumed.StoreName, destination.TargetId, destination.ExpectedVersion,
            value, consumed.Versions.Single().ExpiresAt);
    }

    private SecretExchange Open(ManagedSecretField field, string name, string storeName, string? secretId, int? expectedVersion,
        string? value, DateTimeOffset? expiresAt)
    {
        var store = stores.Get(storeName);
        DefaultWritableSecretStore.EnsureWritable(store.Descriptor);
        if (!store.IsRecordBacked)
            throw new SecretStoreConfigurationException("Conditional exchange requires a record-backed store.");

        return new SecretExchange(value, expectedVersion, async (result, cancellationToken) =>
        {
            if (expiresAt <= clock.GetUtcNow())
                throw new SecretNotFoundException();

            var written = secretId is null
                ? await selected.Implementation.CreateAsync(field.TenantId, new CreateSecretRequest
                {
                    Name = name,
                    StoreName = storeName,
                    TypeName = SecretTypeNames.Text,
                    OwnerId = field.OwnerId,
                    Value = result
                }, cancellationToken)
                : await selected.Implementation.RotateAsync(field.TenantId, name, new RotateSecretRequest
                {
                    ExpectedOwnerId = field.OwnerId,
                    ExpectedSecretId = secretId,
                    ExpectedVersion = expectedVersion,
                    Value = result
                }, cancellationToken);
            return written.CurrentVersion ?? throw new InvalidOperationException("The exchange did not produce an active value.");
        }, async () =>
        {
            try
            {
                await selected.Implementation.DeleteAsync(field.TenantId, name, field.OwnerId, CancellationToken.None);
            }
            catch (SecretNameInUseException)
            {
            }
        });
    }
}
