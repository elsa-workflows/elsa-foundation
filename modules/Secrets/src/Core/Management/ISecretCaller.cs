using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Secrets.Core.Management;

/// <summary>Trusted host adapter for the current scope. An audit-only caller cannot grant access.</summary>
public interface ISecretCaller
{
    string? ActorId { get; }

    /// <summary>Checks the scoped caller's access to one secret or, for a null name, the tenant inventory.</summary>
    /// <remarks>
    /// Check the tenant and the normalized name. For an exact permission match, compare <paramref name="permission"/>
    /// with the expected constant normalized by <see cref="PermissionKey.NormalizeRequirement"/>.
    /// Use <see cref="PermissionKey.Grants"/> when applying Elsa's grant rules.
    /// </remarks>
    Task<OperationAuthorization> AuthorizeAsync(string permission, string tenantId, string? normalizedName, CancellationToken cancellationToken) =>
        Task.FromResult(OperationAuthorization.Forbidden);

    /// <summary>
    /// A host can authorize a registered integration in place of a general grant.
    /// Hosts without such a policy retain both checks.
    /// </summary>
    async Task<OperationAuthorization> AuthorizeIntegrationAsync(string permission, string integrationPermission,
        string tenantId, string normalizedName, CancellationToken cancellationToken)
    {
        var access = await AuthorizeAsync(integrationPermission, tenantId, normalizedName, cancellationToken);
        return access.IsGranted()
            ? await AuthorizeAsync(permission, tenantId, normalizedName, cancellationToken)
            : access;
    }
}
