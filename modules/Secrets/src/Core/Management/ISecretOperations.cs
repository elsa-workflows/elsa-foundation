using Elsa.Primitives.Persistence;
using Elsa.Secrets.Core.Management.List;
using Elsa.Secrets.Core.Stores;

namespace Elsa.Secrets.Core.Management;

/// <summary>Host-selected implementation behind the protected service. Consumers use <see cref="ISecretAdministration"/>.</summary>
public interface ISecretOperations
{
    Task<SecretMetadata> CreateAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken = default);

    /// <summary>Withdraw only the unchanged creation if the owner fails to save.</summary>
    Task<PendingSecretCreation> CreatePendingAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken = default);

    /// <summary>Apply <see cref="SecretInventoryScope"/> before filtering, counting and paging the inventory.</summary>
    Task<Page<SecretMetadata>> ListAsync(string tenantId, SecretQuery query, CancellationToken cancellationToken = default);

    /// <summary>Return the secret identity and revision from the same read for managed replacements.</summary>
    Task<SecretMetadata?> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Enforce every supplied owner, identity, revision and version condition. A stale record revision throws
    /// <see cref="SecretChangedException"/>. Time passing alone does not change a revision.
    /// </summary>
    Task<SecretMetadata> RotateAsync(string tenantId, string name, RotateSecretRequest request, CancellationToken cancellationToken = default);

    Task<SecretMetadata> UpdateAsync(string tenantId, string name, string? displayName, string? description = null, CancellationToken cancellationToken = default);

    Task<SecretMetadata?> RevokeAsync(string tenantId, string name, CancellationToken cancellationToken = default);

    Task<SecretTestResult> TestAsync(string tenantId, string name, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(string tenantId, string name, string? expectedOwnerId = null, CancellationToken cancellationToken = default);
}
