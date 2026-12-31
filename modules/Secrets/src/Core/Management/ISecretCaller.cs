using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Secrets.Core.Management;

/// <summary>Trusted host adapter for the current scope. An audit-only caller cannot grant access.</summary>
public interface ISecretCaller
{
    string? ActorId { get; }

    /// <summary>A null name requests the tenant inventory. Individual operations always supply a normalized name.</summary>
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
