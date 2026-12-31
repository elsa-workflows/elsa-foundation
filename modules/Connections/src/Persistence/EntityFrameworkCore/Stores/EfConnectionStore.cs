using System.Data.Common;
using System.Text.Json;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Persistence;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Connections.Persistence.EntityFrameworkCore.Stores;

internal sealed class EfConnectionStore(DbContext context) : IConnectionStore
{
    private static readonly JsonSerializerOptions Json = new(Elsa.Serialization.Core.JsonBaseline.Options);
    private DbSet<ConnectionRecord> Connections => context.Set<ConnectionRecord>();
    private DbSet<ConnectionSecretReferenceRecord> SecretReferences => context.Set<ConnectionSecretReferenceRecord>();

    public ValueTask<ConnectionStoreCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var provider = context.Database.ProviderName ?? "unconfigured";
        var durable = provider is EfProviderNames.SqlServer or EfProviderNames.PostgreSql or EfProviderNames.MySql;
        if (provider == EfProviderNames.Sqlite)
        {
            var connection = context.Database.GetDbConnection();
            var factory = DbProviderFactories.GetFactory(connection);
            if (factory is null) return ValueTask.FromResult(new ConnectionStoreCapabilities(provider, false));
            var builder = factory.CreateConnectionStringBuilder() ?? new DbConnectionStringBuilder();
            builder.ConnectionString = connection.ConnectionString;
            var source = new[] { "Data Source", "DataSource", "Filename" }.Select(key => builder.TryGetValue(key, out var value) ? value?.ToString() : null)
                .FirstOrDefault(value => value is not null) ?? connection.DataSource;
            var memory = builder.TryGetValue("Mode", out var mode) && string.Equals(mode?.ToString(), "Memory", StringComparison.OrdinalIgnoreCase);
            var path = source;
            if (source.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                // SQLite decodes percent escapes in URI keys/values and discards fragments.
                // An omitted path is a temporary database, even without mode=memory.
                var uri = source[5..].Split('#', 2)[0];
                var parts = uri.Split('?', 2);
                path = parts[0];
                if (path.StartsWith("//", StringComparison.Ordinal))
                {
                    var slash = path.IndexOf('/', 2);
                    path = slash < 0 ? "" : path[slash..];
                }
                path = Uri.UnescapeDataString(path);
                if (parts.Length == 2)
                    foreach (var parameter in parts[1].Split('&'))
                    {
                        var pair = parameter.Split('=', 2);
                        var key = Uri.UnescapeDataString(pair[0]);
                        var value = pair.Length == 2 ? Uri.UnescapeDataString(pair[1]) : "";
                        memory |= key.Equals("mode", StringComparison.OrdinalIgnoreCase) && value.Equals("memory", StringComparison.OrdinalIgnoreCase);
                        // Custom VFS persistence is not established by this provider profile.
                        memory |= key.Equals("vfs", StringComparison.OrdinalIgnoreCase) || key.Contains('\0') || value.Contains('\0');
                    }
            }
            memory |= path.Equals(":memory:", StringComparison.OrdinalIgnoreCase) || path.Contains('\0');
            durable = !string.IsNullOrWhiteSpace(path) && !memory;
        }
        return ValueTask.FromResult(new ConnectionStoreCapabilities(provider, durable));
    }

    public async ValueTask<ConnectionDocument?> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default)
    {
        var tenantKey = ConnectionKeys.Tenant(tenantId);
        var key = ConnectionKeys.Name(name);
        try
        {
            var row = await Connections.AsNoTracking().SingleOrDefaultAsync(x => x.TenantLookupKey == tenantKey && x.NormalizedName == key, cancellationToken);
            return row is null ? null : Read(row);
        }
        catch (OperationCanceledException) { throw; }
        catch (ConnectionStoreException) { throw; }
        catch (Exception exception) { throw Failure(name, exception); }
    }

    public async ValueTask<IReadOnlyList<ConnectionDocument>> ListAsync(string tenantId, ConnectionQuery? query = null, CancellationToken cancellationToken = default)
    {
        var tenantKey = ConnectionKeys.Tenant(tenantId);
        var rows = Connections.AsNoTracking().Where(x => x.TenantLookupKey == tenantKey);
        if (query?.TypeName is { Length: > 0 } type)
        {
            var key = ConnectionKeys.Lookup(type);
            rows = rows.Where(x => x.TypeLookupKey == key);
        }
        if (query?.AuthScheme is { Length: > 0 } scheme)
        {
            var key = ConnectionKeys.Lookup(scheme);
            rows = rows.Where(x => x.SchemeLookupKey == key);
        }
        if (query?.Search is { Length: > 0 } search)
        {
            var key = ConnectionKeys.Fold(search);
            rows = rows.Where(x => x.NameSearchKey.Contains(key) || x.DisplayNameSearchKey.Contains(key));
        }
        var take = query is { PageSize: > 0 } ? Math.Min(query.PageSize, 250) : 50;
        try { return (await rows.OrderBy(x => x.NormalizedName).Take(take).ToListAsync(cancellationToken)).Select(Read).ToArray(); }
        catch (OperationCanceledException) { throw; }
        catch (ConnectionStoreException) { throw; }
        catch (Exception exception) { throw Failure("connection", exception); }
    }

    public async ValueTask<bool> IsSecretReferencedAsync(string tenantId, string secretName, string? excludedConnectionName = null, CancellationToken cancellationToken = default)
    {
        var tenantKey = ConnectionKeys.Tenant(tenantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(secretName);
        var secret = ConnectionKeys.Secret(secretName);
        var excluded = excludedConnectionName is null ? null : ConnectionKeys.Name(excludedConnectionName);
        try
        {
            // An unreadable document cannot establish that deleting its referenced secret is safe.
            if (await Connections.Where(x => x.TenantLookupKey == tenantKey).Select(x => x.SchemaVersion)
                .Concat(SecretReferences.Where(x => x.TenantLookupKey == tenantKey).Select(x => x.SchemaVersion))
                .AnyAsync(version => version != ConnectionsEfModule.SchemaVersion, cancellationToken))
                throw new ConnectionStoreException("connection", "Connection references cannot be inspected in an unsupported stored schema.", new InvalidDataException());
            return await SecretReferences.AnyAsync(x => x.TenantLookupKey == tenantKey && x.SecretLookupHash == secret &&
                (excluded == null || x.NormalizedName != excluded), cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (ConnectionStoreException) { throw; }
        catch (Exception exception) { throw Failure("connection", exception); }
    }

    public async ValueTask<bool> TryAddAsync(ConnectionDocument document, CancellationToken cancellationToken = default)
    {
        var (row, _) = Prepare(document, increment: false);
        try
        {
            await using var transaction = await EfSharedTransaction.BeginAsync([context], cancellationToken);
            var owned = transaction.Context<DbContext>();
            owned.Set<ConnectionRecord>().Add(row);
            owned.Set<ConnectionSecretReferenceRecord>().AddRange(References(row));
            await owned.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch (Exception exception) when (EfRelationalExceptionClassifier.IsSaveConflict(exception, EfWriteConflict.UniqueKey)) { return false; }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { throw Failure(document.Definition.Name, exception); }
    }

    public async ValueTask SaveAsync(ConnectionDocument document, CancellationToken cancellationToken = default)
    {
        var (row, expected) = Prepare(document, increment: true);
        try
        {
            await using var transaction = await EfSharedTransaction.BeginAsync([context], cancellationToken);
            var owned = transaction.Context<DbContext>();
            var selected = WritableRecords(owned, row.TenantLookupKey, row.NormalizedName);
            if (!await TryReserveAsync(selected, expected, row.Version, cancellationToken))
                throw new ConnectionConflictException(row.NormalizedName, "The connection changed before its metadata could be saved.");
            var changed = await selected.Where(record => record.Version == row.Version)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(record => record.Payload, row.Payload)
                    .SetProperty(record => record.NameSearchKey, row.NameSearchKey)
                    .SetProperty(record => record.DisplayNameSearchKey, row.DisplayNameSearchKey)
                    .SetProperty(record => record.TypeLookupKey, row.TypeLookupKey)
                    .SetProperty(record => record.SchemeLookupKey, row.SchemeLookupKey), cancellationToken);
            if (changed != 1)
                throw new ConnectionConflictException(document.Definition.Name, "The connection changed before its metadata could be saved.");
            await DeleteReferencesAsync(owned, row.TenantLookupKey, row.NormalizedName, cancellationToken);
            owned.Set<ConnectionSecretReferenceRecord>().AddRange(References(row));
            await owned.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (ConnectionConflictException) { throw; }
        catch (Exception exception) { throw Failure(document.Definition.Name, exception); }
    }

    public Task<bool> DeleteAsync(string tenantId, string name, CancellationToken cancellationToken = default) =>
        DeleteCoreAsync(tenantId, name, null, cancellationToken);

    public Task<bool> TryDeleteAsync(string tenantId, string name, ConnectionRevision expected, CancellationToken cancellationToken = default) =>
        DeleteCoreAsync(tenantId, name, expected, cancellationToken);

    private async Task<bool> DeleteCoreAsync(string tenantId, string name, ConnectionRevision? expected, CancellationToken cancellationToken)
    {
        var tenantKey = ConnectionKeys.Tenant(tenantId);
        var key = ConnectionKeys.Name(name);
        try
        {
            await using var transaction = await EfSharedTransaction.BeginAsync([context], cancellationToken);
            var owned = transaction.Context<DbContext>();
            var selected = WritableRecords(owned, tenantKey, key);
            if (expected is { } revision)
            {
                // A delete remains possible even after the last representable save.
                var reservedVersion = revision.Version == int.MaxValue ? int.MaxValue - 1 : revision.Version + 1;
                if (!await TryReserveAsync(selected, revision, reservedVersion, cancellationToken))
                    return false;
            }

            if (await selected.ExecuteDeleteAsync(cancellationToken) != 1)
                return false;

            // Keep reference cleanup atomic even when a SQLite host disabled FK enforcement.
            await DeleteReferencesAsync(owned, tenantKey, key, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) { throw Failure(name, exception); }
    }

    private static Task DeleteReferencesAsync(DbContext context, string tenantKey, string name, CancellationToken cancellationToken) =>
        context.Set<ConnectionSecretReferenceRecord>()
            .Where(reference => reference.TenantLookupKey == tenantKey && reference.NormalizedName == name)
            .ExecuteDeleteAsync(cancellationToken);

    private static IQueryable<ConnectionRecord> WritableRecords(DbContext context, string tenantKey, string name) =>
        context.Set<ConnectionRecord>().Where(row =>
            row.TenantLookupKey == tenantKey && row.NormalizedName == name &&
            row.SchemaVersion == ConnectionsEfModule.SchemaVersion &&
            !context.Set<ConnectionSecretReferenceRecord>().Any(reference =>
                reference.TenantLookupKey == tenantKey && reference.NormalizedName == name &&
                reference.SchemaVersion != ConnectionsEfModule.SchemaVersion));

    private static async Task<bool> TryReserveAsync(
        IQueryable<ConnectionRecord> selected,
        ConnectionRevision expected,
        int reservedVersion,
        CancellationToken cancellationToken)
    {
        // The creation identity lives in the payload. Lock the row with a real write before reading it
        // so a delete and re-create cannot intervene. Disposing an uncommitted transaction rolls it back.
        var reserved = await selected.Where(row => row.Version == expected.Version)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Version, reservedVersion), cancellationToken);
        if (reserved != 1)
            return false;

        var locked = await selected.AsNoTracking().SingleAsync(row => row.Version == reservedVersion, cancellationToken);
        // The payload still has the original version. Adjust only this private snapshot for validation.
        locked.Version = expected.Version;
        return Read(locked).GetRevision() == expected;
    }

    private static (ConnectionRecord Row, ConnectionRevision OriginalRevision) Prepare(ConnectionDocument document, bool increment)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(document.Definition);
        ArgumentNullException.ThrowIfNull(document.State);
        // Validate identity before JSON can replace malformed UTF-16 with U+FFFD.
        ConnectionKeys.Tenant(document.Definition.TenantId);
        ConnectionKeys.Name(document.Definition.Name);
        ValidateLookupValues(document);
        var snapshot = Clone(document);
        var tenantKey = ConnectionKeys.Tenant(snapshot.Definition.TenantId);
        var key = ConnectionKeys.Name(snapshot.Definition.Name);
        var originalRevision = snapshot.GetRevision();
        if (increment)
            snapshot.State.Version = checked(originalRevision.Version + 1);

        var row = new ConnectionRecord
        {
            TenantId = snapshot.Definition.TenantId, TenantLookupKey = tenantKey, NormalizedName = key, Version = snapshot.State.Version,
            SchemaVersion = ConnectionsEfModule.SchemaVersion, Payload = JsonSerializer.Serialize(snapshot, Json),
            NameSearchKey = ConnectionKeys.Fold(snapshot.Definition.Name), DisplayNameSearchKey = ConnectionKeys.Fold(snapshot.Definition.DisplayName),
            TypeLookupKey = ConnectionKeys.Lookup(snapshot.Definition.TypeName), SchemeLookupKey = ConnectionKeys.Lookup(snapshot.Definition.AuthScheme)
        };
        return (row, originalRevision);
    }

    private static ConnectionDocument Read(ConnectionRecord row)
    {
        try
        {
            EfSchemaVersion.EnsureReadable(ConnectionsEfModule.Chain, row.SchemaVersion);
            var document = JsonSerializer.Deserialize<ConnectionDocument>(row.Payload, Json) ?? throw new InvalidDataException();
            if (document.Definition.TenantId != row.TenantId || ConnectionKeys.Tenant(document.Definition.TenantId) != row.TenantLookupKey || ConnectionKeys.Name(document.Definition.Name) != row.NormalizedName || document.State.Version != row.Version)
                throw new InvalidDataException("The connection payload does not match its persisted identity and version.");
            return Clone(document);
        }
        catch (Exception exception) { throw Failure(string.IsNullOrWhiteSpace(row.NormalizedName) ? "connection" : row.NormalizedName, exception); }
    }

    private static void ValidateLookupValues(ConnectionDocument document)
    {
        var definition = document.Definition;
        // JSON replacement must not change a routing, setting or credential-reference identity.
        ConnectionKeys.Fold(definition.IncarnationId);
        ConnectionKeys.Fold(definition.TypeName);
        ConnectionKeys.Fold(definition.AuthScheme);
        ConnectionKeys.Fold(definition.DisplayName);
        ArgumentNullException.ThrowIfNull(definition.Settings);
        ArgumentNullException.ThrowIfNull(definition.SecretFields);
        foreach (var name in definition.Settings.Keys) ConnectionKeys.Fold(name);
        foreach (var (name, field) in definition.SecretFields)
        {
            ConnectionKeys.Fold(name);
            ArgumentNullException.ThrowIfNull(field);
            ConnectionKeys.Fold(field.FieldName);
            ConnectionKeys.Fold(field.SourceKind);
            if (field.SecretName is { } secret) ConnectionKeys.Fold(secret);
            if (field.NamedCredentialName is { } credential) ConnectionKeys.Fold(credential);
        }
        if (document.State.GrantSecretName is { } grant) ConnectionKeys.Fold(grant);
    }

    private static ConnectionDocument Clone(ConnectionDocument document)
    {
        var copy = JsonSerializer.Deserialize<ConnectionDocument>(JsonSerializer.Serialize(document, Json), Json)!;
        copy.Definition.Settings = new Dictionary<string, string>(copy.Definition.Settings, StringComparer.OrdinalIgnoreCase);
        copy.Definition.SecretFields = new Dictionary<string, ConnectionSecretField>(copy.Definition.SecretFields, StringComparer.Ordinal);
        return copy;
    }

    private static IEnumerable<ConnectionSecretReferenceRecord> References(ConnectionRecord row) =>
        JsonSerializer.Deserialize<ConnectionDocument>(row.Payload, Json)!.Definition.SecretFields.Values.Where(x => x.SecretName is not null).Select(x => ConnectionKeys.Secret(x.SecretName!)).Distinct(StringComparer.Ordinal)
            .Select(key => new ConnectionSecretReferenceRecord { TenantLookupKey = row.TenantLookupKey, NormalizedName = row.NormalizedName, SecretLookupHash = key, SchemaVersion = row.SchemaVersion });
    private static ConnectionStoreException Failure(string name, Exception cause) => new(name, "The connection metadata store could not complete the operation.", cause);
}
