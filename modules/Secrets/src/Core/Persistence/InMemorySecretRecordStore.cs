namespace Elsa.Secrets.Core.Persistence;

internal sealed class InMemorySecretRecordStore : ISecretRecordStore
{
    private readonly Lock _gate = new();

    // The secret holding each tenant's name, and beside it every secret deleted under that name, by id. A soft delete
    // moves a secret from the first to the second, which frees the name while the deleted secret keeps its history.
    // Only copies go in and come out, so a stored secret never changes.
    private readonly Dictionary<string, SecretRevisionedRecord> _secrets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, SecretRevisionedRecord>> _deleted = new(StringComparer.Ordinal);

    public async ValueTask<Secret?> FindAsync(string tenantId, string normalizedName, CancellationToken cancellationToken = default) =>
        (await FindWithRevisionAsync(tenantId, normalizedName, cancellationToken))?.Secret;

    public ValueTask<SecretRevisionedRecord?> FindWithRevisionAsync(string tenantId, string normalizedName, CancellationToken cancellationToken = default)
    {
        ValidateTenantId(tenantId);
        SecretNameConstraints.Validate(normalizedName);
        cancellationToken.ThrowIfCancellationRequested();
        var key = Key(tenantId, normalizedName);
        lock (_gate)
        {
            // When no secret holds the name, the deleted one with the greatest id (for generated ids, the latest created)
            // still tells a deleted secret from one that never existed.
            var stored = _secrets.GetValueOrDefault(key)
                ?? _deleted.GetValueOrDefault(key)?.Values.MaxBy(candidate => candidate.Secret.Id, StringComparer.Ordinal);
            return new(stored is null ? null : stored with { Secret = stored.Secret.Copy() });
        }
    }

    public ValueTask<SecretRecordStorePage> ListPageAsync(
        string tenantId,
        SecretRecordStoreListRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateTenantId(tenantId);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        Secret[] snapshot;
        lock (_gate)
            snapshot = [.. _secrets.Values.Concat(_deleted.Values.SelectMany(deleted => deleted.Values)).Select(stored => stored.Secret)];

        var filtered = snapshot.Where(secret =>
            string.Equals(secret.TenantId, tenantId, StringComparison.Ordinal) && request.Names.Matches(secret.Name));

        if (request.Status is not null)
            filtered = filtered.Where(secret => secret.Status == request.Status);
        if (request.ExcludedStatus is not null)
            filtered = filtered.Where(secret => secret.Status != request.ExcludedStatus);
        if (request.Search is not null)
        {
            filtered = filtered.Where(secret =>
                secret.Name.Contains(request.Search, StringComparison.OrdinalIgnoreCase) ||
                secret.DisplayName.Contains(request.Search, StringComparison.OrdinalIgnoreCase));
        }
        if (request.TypeName is not null)
            filtered = filtered.Where(secret => StringComparer.OrdinalIgnoreCase.Equals(secret.TypeName, request.TypeName));
        if (request.TypeNames.Count > 0)
            filtered = filtered.Where(secret => request.TypeNames.Contains(secret.TypeName, StringComparer.OrdinalIgnoreCase));
        if (request.StoreName is not null)
            filtered = filtered.Where(secret => StringComparer.OrdinalIgnoreCase.Equals(secret.StoreName, request.StoreName));
        if (request.StoreNames.Count > 0)
            filtered = filtered.Where(secret => request.StoreNames.Contains(secret.StoreName, StringComparer.OrdinalIgnoreCase));
        if (request.Scope is not null)
            filtered = filtered.Where(secret => StringComparer.OrdinalIgnoreCase.Equals(secret.Scope, request.Scope));
        if (request.ActiveOnly)
        {
            var now = request.Now!.Value;
            filtered = filtered.Where(secret =>
                secret.Status == SecretStatus.Active &&
                secret.Versions.Any(version =>
                    version.Status == SecretStatus.Active &&
                    !version.IsExpired(now)));
        }

        var ordered = filtered
            .OrderBy(secret => secret.Name.ToLowerInvariant(), StringComparer.Ordinal)
            .ThenBy(secret => secret.Status == SecretStatus.Deleted)
            .ThenBy(secret => secret.Id, StringComparer.Ordinal)
            .ToArray();
        var items = ordered.Skip(request.Skip).Take(request.Take).Select(secret => secret.Copy()).ToArray();
        return ValueTask.FromResult(new SecretRecordStorePage(items, ordered.LongLength));
    }

    public ValueTask<bool> TryAddAsync(Secret secret, CancellationToken cancellationToken = default)
    {
        ValidateIdentity(secret);
        cancellationToken.ThrowIfCancellationRequested();
        var added = NewRecord(secret);
        lock (_gate)
            return new(TryAdd(added));
    }

    public ValueTask<SecretRevisionSaveResult> SaveAsync(Secret secret, string? expectedRevision, CancellationToken cancellationToken = default)
    {
        ValidateIdentity(secret);
        cancellationToken.ThrowIfCancellationRequested();
        var key = Key(secret.TenantId, secret.Name);
        var saved = NewRecord(secret);
        lock (_gate)
        {
            if (expectedRevision is null)
                return new(TryAdd(saved) ? Saved() : Conflict());
            if (!_secrets.TryGetValue(key, out var holder))
                return new(new SecretRevisionSaveResult(SecretRevisionSaveStatus.NotFound));
            if (!string.Equals(holder.Revision, expectedRevision, StringComparison.Ordinal) ||
                !string.Equals(holder.Secret.Id, secret.Id, StringComparison.Ordinal) ||
                !string.Equals(holder.Secret.OwnerId, secret.OwnerId, StringComparison.Ordinal))
                return new(Conflict());

            // Taking the old state out first is what frees the name when the secret is saved as deleted.
            _secrets.Remove(key);
            if (TryAdd(saved))
                return new(Saved());
            _secrets[key] = holder;
            return new(Conflict());
        }

        SecretRevisionSaveResult Saved() => new(SecretRevisionSaveStatus.Saved, saved.Revision);
        static SecretRevisionSaveResult Conflict() => new(SecretRevisionSaveStatus.Conflict);
    }

    /// <summary>A copy under a new revision. Made before anything stored changes, because copying can throw.</summary>
    private static SecretRevisionedRecord NewRecord(Secret secret) => new(secret.Copy(), Guid.NewGuid().ToString("N"));

    /// <summary>Stores the record, or nothing when another secret has the place.</summary>
    private bool TryAdd(SecretRevisionedRecord record)
    {
        var secret = record.Secret;
        var key = Key(secret.TenantId, secret.Name);
        if (secret.Status != SecretStatus.Deleted)
            return _secrets.TryAdd(key, record);

        if (!_deleted.TryGetValue(key, out var deleted))
            _deleted[key] = deleted = new Dictionary<string, SecretRevisionedRecord>(StringComparer.Ordinal);
        return deleted.TryAdd(secret.Id, record);
    }

    private static string Key(string tenantId, string name) => $"{tenantId.Length}:{tenantId}{name.ToLowerInvariant()}";

    private static void ValidateIdentity(Secret secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        SecretNameConstraints.Validate(secret.Name);
        ValidateTenantId(secret.TenantId);
        SecretNameConstraints.ValidateRecordId(secret.Id);
    }

    private static void ValidateTenantId(string tenantId) => ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
}
