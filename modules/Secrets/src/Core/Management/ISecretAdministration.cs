using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Primitives.Persistence;
using Elsa.Secrets.Core.Management.List;
using Elsa.Secrets.Core.Stores;

namespace Elsa.Secrets.Core.Management;

/// <summary>Authorizes the scoped caller before each operation, with or without HTTP.</summary>
[ProtectedService(typeof(ISecretOperations), typeof(SecretPermissionPolicy))]
public partial interface ISecretAdministration
{
    [RequiresPermission(SecretAdministration.WritePermission)]
    Task<SecretMetadata> CreateAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken = default);

    /// <summary>Withdraw only the unchanged creation if the owner fails to save.</summary>
    [RequiresPermission(SecretAdministration.WritePermission)]
    Task<PendingSecretCreation> CreatePendingAsync(string tenantId, CreateSecretRequest request, CancellationToken cancellationToken = default);

    [RequiresPermission(SecretAdministration.ReadPermission)]
    Task<Page<SecretMetadata>> ListAsync(string tenantId, SecretQuery query, CancellationToken cancellationToken = default);

    [RequiresPermission(SecretAdministration.ReadPermission)]
    Task<SecretMetadata?> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default);

    [RequiresPermission(SecretAdministration.RotatePermission), GenerateTry]
    Task<SecretMetadata> RotateAsync(string tenantId, string name, RotateSecretRequest request, CancellationToken cancellationToken = default);

    [RequiresPermission(SecretAdministration.WritePermission)]
    Task<SecretMetadata> UpdateAsync(string tenantId, string name, string? displayName, string? description = null, CancellationToken cancellationToken = default);

    [RequiresPermission(SecretAdministration.DeletePermission)]
    Task<SecretMetadata?> RevokeAsync(string tenantId, string name, CancellationToken cancellationToken = default);

    [RequiresPermission(SecretAdministration.TestPermission)]
    Task<SecretTestResult> TestAsync(string tenantId, string name, CancellationToken cancellationToken = default);

    [RequiresPermission(SecretAdministration.DeletePermission)]
    Task<bool> DeleteAsync(string tenantId, string name, string? expectedOwnerId = null, CancellationToken cancellationToken = default);
}
