using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Core.Resolution;

namespace Elsa.Connections.Core.Management;

/// <summary>
/// What C# code outside this module may do with service connections, such as a host that sets some up when it starts.
/// The other operations are reachable over HTTP only. Runtime value resolution lives on <see cref="IConnectionResolver"/>.
/// Create and Delete ask the permission gate before they write anything, and the gate throws
/// <see cref="ConnectionUnavailableException"/> when the caller is refused. Create checks the name, owner, type, scheme,
/// settings and credential sources before the gate, so a malformed request is an <see cref="ArgumentException"/> whatever
/// the caller's permissions. The checks that read secrets run after it.
/// </summary>
public interface IConnectionManager
{
    /// <summary>Creates a connection and writes the secrets of its inline credential fields.</summary>
    /// <exception cref="ArgumentException">
    /// The name, owner, type, scheme, settings or credential sources are invalid, a referenced secret is unavailable, or an
    /// existing secret holds the name of a managed credential (including one a concurrent writer created).
    /// </exception>
    /// <exception cref="ConnectionConflictException">
    /// The name is already in use in the tenant, or the save lost a compare-and-swap against a concurrent change.
    /// </exception>
    /// <exception cref="ConnectionUnavailableException">The permission gate refused the caller.</exception>
    /// <exception cref="ConnectionStoreException">
    /// The connection or secret store failed before the create was confirmed saved. The create removes what it wrote on a
    /// best-effort basis (a step that fails is logged), but keeps a connection whose save committed before the store failed.
    /// Retry unless the message says the store configuration must be fixed.
    /// </exception>
    Task<ConnectionMetadata> CreateAsync(string tenantId, CreateConnectionRequest request, CancellationToken cancellationToken = default);

    /// <summary>Finds a connection, or returns null when there is none.</summary>
    /// <exception cref="ConnectionStoreException">The store could not read the connection.</exception>
    Task<ConnectionMetadata?> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default);

    /// <summary>Deletes a connection and the secrets it owns, and returns false when there is none.</summary>
    /// <exception cref="ConnectionUnavailableException">The permission gate refused the caller.</exception>
    /// <exception cref="ConnectionStoreException">A store failed. Some owned secrets may already have been deleted.</exception>
    Task<bool> DeleteAsync(string tenantId, string name, CancellationToken cancellationToken = default);
}
