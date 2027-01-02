using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.Stores;

internal sealed class EfSecretRecordStore(SecretsDbContext context) : ISecretRecordStore
{
    private const int MaximumSubstringSearchCatalogRows = 10_000;

    public async ValueTask<Secret?> FindAsync(
        string tenantId,
        string normalizedName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateIdentity(tenantId, normalizedName);
        var record = await FindRecordAsync(tenantId, normalizedName.ToLowerInvariant(), cancellationToken);
        return record is null ? null : Map(record, tenantId);
    }

    public async ValueTask<SecretRevisionedRecord?> FindWithRevisionAsync(
        string tenantId,
        string normalizedName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateIdentity(tenantId, normalizedName);
        var record = await FindRecordAsync(tenantId, normalizedName.ToLowerInvariant(), cancellationToken);
        if (record is null)
            return null;
        if (EfSchemaVersion.NotReadable(SecretsEfModule.Chain, record.SchemaVersion) ||
            record.ConcurrencyToken is not { Length: 16 })
            throw new InvalidOperationException("The EF secret row has no optimistic concurrency token.");
        return new SecretRevisionedRecord(Map(record, tenantId), SecretRevisionMapper.Revision(record.ConcurrencyToken));
    }

    public async ValueTask<SecretRecordStorePage> ListPageAsync(
        string tenantId,
        SecretRecordStoreListRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateTenantId(tenantId);
        ArgumentNullException.ThrowIfNull(request);
        if (IsContradictory(request))
            return new SecretRecordStorePage([], 0);

        var catalog = context.Secrets.AsNoTracking().Where(row => row.TenantId == tenantId);
        var names = request.Names.NormalizedNames;
        if (names.Count > 0)
            catalog = request.Names.Exclude
                ? catalog.Where(row => !names.Contains(row.NormalizedName))
                : catalog.Where(row => names.Contains(row.NormalizedName));
        else if (!request.Names.Exclude)
            return new SecretRecordStorePage([], 0);

        if (request.Search is not null)
        {
            // A name can have many deleted predecessors. Count them only in searches that can return them.
            if (request.ActiveOnly || request.ExcludedStatus == SecretStatus.Deleted ||
                request.Status is not (null or SecretStatus.Deleted))
                catalog = catalog.Where(row => row.Tombstone == "");

            await EnsureSubstringSearchCatalogBound(catalog, cancellationToken);
        }

        var query = ListQuery(catalog, request);
        var totalCount = await query.LongCountAsync(cancellationToken);
        var records = await OrderByName(query)
            .Skip(request.Skip)
            .Take(request.Take)
            .ToListAsync(cancellationToken);
        var items = records.Select(record => Map(record, tenantId)).ToArray();
        return new SecretRecordStorePage(items, totalCount);
    }

    public async ValueTask<bool> TryAddAsync(Secret secret, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(secret);
        ValidateIdentity(secret);
        var record = NewRecord(secret);
        // Only the row holding the name refuses a new secret; rows of secrets deleted under it do not.
        var exists = await context.Secrets.AnyAsync(
            row => row.TenantId == record.TenantId &&
                   row.NormalizedName == record.NormalizedName &&
                   row.Tombstone == record.Tombstone,
            cancellationToken);
        if (exists)
            return false;

        var added = context.Secrets.Add(record);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (Exception exception) when (EfRelationalExceptionClassifier.IsSaveConflict(exception, EfWriteConflict.UniqueKey))
        {
            return false;
        }
        catch (Exception exception) when (EfRelationalExceptionClassifier.IsProviderFailure(exception))
        {
            throw new InvalidOperationException($"Could not add secret '{secret.Name}'.", exception);
        }
        finally
        {
            added.State = EntityState.Detached;
        }
    }

    public async ValueTask<SecretRevisionSaveResult> SaveAsync(
        Secret secret,
        string? expectedRevision,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(secret);
        if (!SecretRevisionMapper.TryParse(expectedRevision, out var expectedToken))
            return SecretRevisionMapper.InvalidRevision();

        ValidateIdentity(secret);
        var normalizedName = SecretRecordMapper.NormalizedName(secret);
        var tombstone = SecretRecordMapper.Tombstone(secret);
        // A revision guards the row holding the name: a deleted secret's row is history, and no revision saves over it.
        // A create, which has no revision, targets the row its secret maps to.
        var existing = await context.Secrets.FindAsync([secret.TenantId, normalizedName, expectedToken is null ? tombstone : ""], cancellationToken);
        SecretRecord? saved = null;
        try
        {
            if (existing is not null)
                EfSchemaVersion.EnsureReadable(SecretsEfModule.Chain, existing.SchemaVersion);

            if (expectedToken is null)
            {
                if (existing is not null)
                    return new SecretRevisionSaveResult(SecretRevisionSaveStatus.Conflict);
                saved = NewRecord(secret);
                context.Secrets.Add(saved);
            }
            else if (existing is null)
            {
                return new SecretRevisionSaveResult(SecretRevisionSaveStatus.NotFound);
            }
            else if (!SecretRevisionMapper.SameToken(existing.ConcurrencyToken, expectedToken) ||
                     !HasSameIdentity(Map(existing, secret.TenantId), secret))
            {
                return new SecretRevisionSaveResult(SecretRevisionSaveStatus.Conflict);
            }
            else if (tombstone.Length == 0)
            {
                SecretRecordMapper.CopyTo(secret, existing);
                saved = existing;
            }
            else
            {
                // Deleting frees the name. The row that held it goes in the same save that adds the secret's tombstoned row,
                // so the delete is one atomic change, and the delete of the old row still carries the revision compared above.
                context.Secrets.Remove(existing);
                saved = NewRecord(secret);
                context.Secrets.Add(saved);
            }

            await context.SaveChangesAsync(cancellationToken);
            return new SecretRevisionSaveResult(SecretRevisionSaveStatus.Saved, SecretRevisionMapper.Revision(saved.ConcurrencyToken));
        }
        catch (Exception exception) when (EfRelationalExceptionClassifier.IsSaveConflict(
            exception, EfWriteConflict.Concurrency | EfWriteConflict.UniqueKey))
        {
            return new SecretRevisionSaveResult(SecretRevisionSaveStatus.Conflict);
        }
        catch (Exception exception) when (EfRelationalExceptionClassifier.IsProviderFailure(exception))
        {
            throw new InvalidOperationException($"Could not save secret '{secret.Name}'.", exception);
        }
        finally
        {
            // FindAsync can reuse a stale revision. A cancelled delete can leave both the live row and its tombstone pending.
            if (existing is not null)
                context.Entry(existing).State = EntityState.Detached;
            if (saved is not null && saved != existing)
                context.Entry(saved).State = EntityState.Detached;
        }
    }

    /// <summary>
    /// The row holding the name or, when no secret holds it, the deleted one with the greatest tombstone (for generated
    /// ids, the latest created). A deleted row is returned so a read can tell a deleted secret from one that never
    /// existed; it never shadows the secret holding the name.
    /// </summary>
    private Task<SecretRecord?> FindRecordAsync(string tenantId, string normalizedName, CancellationToken cancellationToken) =>
        context.Secrets.AsNoTracking()
            .Where(row => row.TenantId == tenantId && row.NormalizedName == normalizedName)
            .OrderBy(row => row.Tombstone != "")
            .ThenByDescending(row => row.Tombstone)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// The row a write adds for <paramref name="secret"/>. A row that holds a name is added only when the row its delete
    /// will write under the secret's id fits the key as well, so a secret this store accepts can always be deleted.
    /// </summary>
    private static SecretRecord NewRecord(Secret secret)
    {
        var record = SecretRecordMapper.ToRecord(secret);
        if (record.Tombstone.Length == 0)
            SecretNameConstraints.ValidateKeyLength(record.TenantId, record.NormalizedName, secret.Id);
        return record;
    }

    private static IQueryable<SecretRecord> ListQuery(IQueryable<SecretRecord> query, SecretRecordStoreListRequest request)
    {
        if (request.Search is not null)
        {
            var searchKey = SecretsSearchKeys.SearchKey(request.Search);
            query = query.Where(row =>
                row.NameSearchKey.Contains(searchKey) ||
                row.DisplayNameSearchKey.Contains(searchKey));
        }

        if (request.TypeName is not null)
        {
            var typeKey = SecretsSearchKeys.LookupKey(request.TypeName);
            query = query.Where(row => row.TypeNameLookupKey == typeKey);
        }

        if (request.TypeNames.Count > 0)
        {
            var typeKeys = request.TypeNames.Select(SecretsSearchKeys.LookupKey).ToArray();
            query = query.Where(row => typeKeys.Contains(row.TypeNameLookupKey));
        }

        if (request.StoreName is not null)
        {
            var storeKey = SecretsSearchKeys.LookupKey(request.StoreName);
            query = query.Where(row => row.StoreNameLookupKey == storeKey);
        }

        if (request.StoreNames.Count > 0)
        {
            var storeKeys = request.StoreNames.Select(SecretsSearchKeys.LookupKey).ToArray();
            query = query.Where(row => storeKeys.Contains(row.StoreNameLookupKey));
        }

        if (request.Scope is not null)
        {
            var scopeKey = SecretsSearchKeys.LookupKey(request.Scope);
            query = query.Where(row => row.ScopeLookupKey == scopeKey);
        }

        if (request.ActiveOnly)
        {
            var now = request.Now!.Value.ToUniversalTime();
            var active = SecretsSearchKeys.StatusValue(SecretStatus.Active);
            // Split predicates so EF can translate the nullable DateTimeOffset comparison
            // (Sqlite stores it as ticks; SqlServer/Npgsql keep native types).
            query = query.Where(row => row.Status == active);
            query = query.Where(row =>
                row.HasNonExpiringActiveVersion ||
                (row.MaxActiveVersionExpiresAt != null && row.MaxActiveVersionExpiresAt > now));
        }
        else if (request.Status is not null)
        {
            var status = SecretsSearchKeys.StatusValue(request.Status.Value);
            query = query.Where(row => row.Status == status);
        }

        if (request.ExcludedStatus is not null && !request.ActiveOnly && request.Status is null)
        {
            var excluded = SecretsSearchKeys.StatusValue(request.ExcludedStatus.Value);
            query = query.Where(row => row.Status != excluded);
        }

        return query;
    }

    private static IOrderedQueryable<SecretRecord> OrderByName(IQueryable<SecretRecord> records) =>
        records.OrderBy(row => row.NormalizedName).ThenBy(row => row.Tombstone);

    private static async Task EnsureSubstringSearchCatalogBound(IQueryable<SecretRecord> catalog, CancellationToken cancellationToken)
    {
        // Stop at the first row over the limit, before applying the substring filter.
        if (await OrderByName(catalog).Skip(MaximumSubstringSearchCatalogRows).AnyAsync(cancellationToken))
        {
            throw new InvalidOperationException(
                "Secret substring search is limited to scoped catalogs containing at most 10,000 rows; narrow the storage scope before searching.");
        }
    }

    private static bool HasSameIdentity(Secret stored, Secret incoming) =>
        string.Equals(stored.Id, incoming.Id, StringComparison.Ordinal) &&
        string.Equals(stored.OwnerId, incoming.OwnerId, StringComparison.Ordinal);

    private static Secret Map(SecretRecord record, string tenantId)
    {
        EfSchemaVersion.EnsureReadable(SecretsEfModule.Chain, record.SchemaVersion);
        var secret = SecretRecordMapper.Parse(SecretsEfModule.Chain.Upcast<SecretRecord>(record.SchemaVersion, (nameof(record.Payload), record.Payload))[nameof(record.Payload)]!);
        if (!string.Equals(secret.TenantId, tenantId, StringComparison.Ordinal) ||
            !string.Equals(record.TenantId, tenantId, StringComparison.Ordinal) ||
            !string.Equals(record.NormalizedName, SecretRecordMapper.NormalizedName(secret), StringComparison.Ordinal) ||
            !string.Equals(record.Tombstone, SecretRecordMapper.Tombstone(secret), StringComparison.Ordinal))
            throw new InvalidOperationException("The stored secret does not match the key of its row.");
        return secret;
    }

    private static bool IsContradictory(SecretRecordStoreListRequest request) =>
        request.Status is not null && request.Status == request.ExcludedStatus ||
        request.ActiveOnly &&
        (request.Status is not null && request.Status != SecretStatus.Active ||
         request.ExcludedStatus == SecretStatus.Active);

    private static void ValidateIdentity(string tenantId, string normalizedName)
    {
        ValidateTenantId(tenantId);
        SecretNameConstraints.Validate(normalizedName);
    }

    private static void ValidateIdentity(Secret secret)
    {
        ValidateIdentity(secret.TenantId, secret.Name);
        SecretNameConstraints.ValidateRecordId(secret.Id);
    }

    private static void ValidateTenantId(string tenantId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        if (tenantId.Length > 256)
            throw new ArgumentException("A secret tenant ID cannot exceed 256 characters.", nameof(tenantId));
    }
}
