using Elsa.Connections.Core.Management;

namespace Elsa.Connections.Core.Persistence;

/// <summary>
/// Persistence of connection definition and state. The default is in-memory; a durable package
/// replaces it. Lookups are tenant-scoped.
/// </summary>
public interface IConnectionStore
{
    /// <summary>Reports the selected metadata backend. Unknown providers do not imply restart persistence.</summary>
    ValueTask<ConnectionStoreCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(new ConnectionStoreCapabilities("unspecified", false));
    }

    ValueTask<ConnectionDocument?> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks persisted connection fields for a tenant-scoped secret reference, optionally excluding
    /// the connection whose next state the caller is preparing. This is an existence check, not an
    /// atomic guard against a concurrent rebind and delete.
    /// </summary>
    ValueTask<bool> IsSecretReferencedAsync(
        string tenantId,
        string secretName,
        string? excludedConnectionName = null,
        CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<ConnectionDocument>> ListAsync(string tenantId, ConnectionQuery? query = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns false without writing if the tenant already has a connection with this name.
    /// On success the store preserves the supplied <see cref="ConnectionState.Version"/> so that the manager
    /// can roll back a failed creation with <see cref="DeleteAsync(string, string, int, CancellationToken)"/>.
    /// </summary>
    ValueTask<bool> TryAddAsync(ConnectionDocument document, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a document with compare-and-swap on <see cref="ConnectionState.Version"/>. The save succeeds
    /// only when the stored version and ordinal creation identity equal the document's, and then stores the document with the version
    /// incremented by one. Otherwise, including when the stored document was deleted, it throws
    /// <see cref="Management.ConnectionConflictException"/> and writes nothing. The manager relies on this
    /// so that a concurrent update, revoke or test never overwrites another one. Whether the new version is
    /// also written back onto <paramref name="document"/> is up to the implementation, so read the document
    /// again before saving it a second time.
    /// A known creation identity is immutable; save cannot replace it or restore a deleted incarnation when revisions
    /// repeat. Legacy empty identities can update only an equally empty legacy identity and remain unqualified for
    /// identity-bound mappings. Establishing a trustworthy identity for legacy data requires explicit owner adoption.
    /// </summary>
    ValueTask SaveAsync(ConnectionDocument document, CancellationToken cancellationToken = default);

    ValueTask<bool> DeleteAsync(string tenantId, string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes the document only while its stored <see cref="ConnectionState.Version"/> equals
    /// <paramref name="expectedVersion"/>, checking and deleting atomically. Returns false, and deletes nothing, when
    /// there is no document or it is at another version. The manager rolls a failed create back with it, so the
    /// rollback cannot remove a document that another request has saved since.
    /// </summary>
    ValueTask<bool> DeleteAsync(string tenantId, string name, int expectedVersion, CancellationToken cancellationToken = default);
}
