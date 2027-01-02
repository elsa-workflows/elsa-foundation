using System.Collections.Concurrent;
using Elsa.Connections.Core.Management;

namespace Elsa.Connections.Core.Persistence;

internal sealed class InMemoryConnectionStore : IConnectionStore
{
    public ValueTask<ConnectionStoreCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new ConnectionStoreCapabilities("in-memory", false));
    }

    private readonly ConcurrentDictionary<(string TenantId, string Name), ConnectionDocument> _documents = new(new ConnectionKeyComparer());

    public ValueTask<ConnectionDocument?> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default)
    {
        Validate(tenantId, name);
        cancellationToken.ThrowIfCancellationRequested();
        _documents.TryGetValue(Key(tenantId, name), out var document);
        return new(document?.Copy());
    }

    public ValueTask<bool> IsSecretReferencedAsync(
        string tenantId,
        string secretName,
        string? excludedConnectionName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(secretName);
        cancellationToken.ThrowIfCancellationRequested();

        var isReferenced = _documents.Values.Any(document =>
            string.Equals(document.Definition.TenantId, tenantId, StringComparison.Ordinal) &&
            !string.Equals(document.Definition.Name, excludedConnectionName, StringComparison.OrdinalIgnoreCase) &&
            document.Definition.SecretFields.Values.Any(field =>
                string.Equals(field.SecretName, secretName, StringComparison.OrdinalIgnoreCase)));

        return new(isReferenced);
    }

    public ValueTask<IReadOnlyList<ConnectionDocument>> ListAsync(string tenantId, ConnectionQuery? query = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        cancellationToken.ThrowIfCancellationRequested();

        IEnumerable<ConnectionDocument> items = _documents.Values
            .Where(document => string.Equals(document.Definition.TenantId, tenantId, StringComparison.Ordinal));

        if (query?.TypeName is { Length: > 0 } typeName)
            items = items.Where(document => string.Equals(document.Definition.TypeName, typeName, StringComparison.OrdinalIgnoreCase));
        if (query?.AuthScheme is { Length: > 0 } scheme)
            items = items.Where(document => string.Equals(document.Definition.AuthScheme, scheme, StringComparison.OrdinalIgnoreCase));
        if (query?.Search is { Length: > 0 } search)
        {
            items = items.Where(document =>
                document.Definition.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                document.Definition.DisplayName.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        var pageSize = query is { PageSize: > 0 } ? Math.Min(query.PageSize, 250) : 50;
        var list = items
            .OrderBy(document => document.Definition.Name, StringComparer.OrdinalIgnoreCase)
            .Take(pageSize)
            .Select(document => document.Copy())
            .ToArray();
        return new(list);
    }

    public ValueTask<bool> TryAddAsync(ConnectionDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = document.Copy();
        Validate(snapshot.Definition.TenantId, snapshot.Definition.Name);
        return new(_documents.TryAdd(Key(snapshot.Definition.TenantId, snapshot.Definition.Name), snapshot));
    }

    public ValueTask SaveAsync(ConnectionDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();
        var next = document.Copy();
        Validate(next.Definition.TenantId, next.Definition.Name);
        var key = Key(next.Definition.TenantId, next.Definition.Name);
        var expected = next.GetRevision();
        next.State.Version = checked(expected.Version + 1);
        while (true)
        {
            if (!_documents.TryGetValue(key, out var current) || current.GetRevision() != expected)
            {
                throw new ConnectionConflictException(
                    document.Definition.Name,
                    $"Connection '{document.Definition.Name}' was changed by another request.");
            }

            if (_documents.TryUpdate(key, next, current))
                return ValueTask.CompletedTask;
        }
    }

    public Task<bool> DeleteAsync(string tenantId, string name, CancellationToken cancellationToken = default)
    {
        Validate(tenantId, name);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_documents.TryRemove(Key(tenantId, name), out _));
    }

    public Task<bool> TryDeleteAsync(string tenantId, string name, ConnectionRevision expected, CancellationToken cancellationToken = default)
    {
        Validate(tenantId, name);
        cancellationToken.ThrowIfCancellationRequested();
        var key = Key(tenantId, name);
        while (_documents.TryGetValue(key, out var current))
        {
            if (current.GetRevision() != expected)
                return Task.FromResult(false);

            // Removes the entry only while it is still the one read, so a concurrent save or re-add is never deleted.
            if (_documents.TryRemove(new KeyValuePair<(string TenantId, string Name), ConnectionDocument>(key, current)))
                return Task.FromResult(true);
        }

        return Task.FromResult(false);
    }

    private static void Validate(string tenantId, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
    }

    private static (string TenantId, string Name) Key(string tenantId, string name) => (tenantId, name.Trim().ToLowerInvariant());

    private sealed class ConnectionKeyComparer : IEqualityComparer<(string TenantId, string Name)>
    {
        public bool Equals((string TenantId, string Name) left, (string TenantId, string Name) right) =>
            StringComparer.Ordinal.Equals(left.TenantId, right.TenantId) &&
            StringComparer.OrdinalIgnoreCase.Equals(left.Name, right.Name);

        public int GetHashCode((string TenantId, string Name) key) =>
            HashCode.Combine(StringComparer.Ordinal.GetHashCode(key.TenantId), StringComparer.OrdinalIgnoreCase.GetHashCode(key.Name));
    }
}
