using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Authorization;

namespace Elsa.Studio.Api.Authorization;

/// <summary>
/// The public half of the Studio bridge's browser-request authorization (ADR 0037): the names a Studio module needs
/// to gate its own bridge endpoints behind the host's user-session gate without referencing the host application.
/// The host owns the authentication scheme and the handler that decides a
/// <see cref="StudioBridgePermissionRequirement"/>; a module only declares which permission an endpoint needs.
/// </summary>
public static class StudioBridgeAuthorization
{
    /// <summary>The coarse Studio user-session policy.</summary>
    public const string PolicyName = "StudioManagementBridge";

    /// <summary>Reads studio/backend module management.</summary>
    public const string ModuleManagementReadPolicyName = "StudioManagementBridge:ModuleManagement.Read";

    /// <summary>Changes studio/backend module management.</summary>
    public const string ModuleManagementManagePolicyName = "StudioManagementBridge:ModuleManagement.Manage";

    /// <summary>The module-management read permission key.</summary>
    public const string ModuleManagementReadPermission = "module-management:read";

    /// <summary>The module-management manage permission key.</summary>
    public const string ModuleManagementManagePermission = "module-management:manage";

    /// <summary>The authentication scheme backing the host's bearer-introspection gate.</summary>
    public const string SchemeName = "StudioManagementBridgeAuth";

    /// <summary>
    /// The backend identity claim type carrying a granted permission key. The host's introspection projects each
    /// permission from the backend session onto a claim of this type.
    /// </summary>
    public const string PermissionClaimType = IdentityClaimTypes.Permission;

    /// <summary>The verified tenant projected by Studio's stable host identity bridge.</summary>
    public const string TenantClaimType = "elsa.studio.tenant";

    /// <summary>
    /// Builds a host-control permission policy: the bridge's bearer-introspection scheme, an authenticated user, and a
    /// <see cref="StudioBridgePermissionRequirement"/> for <paramref name="permission"/>. An unauthenticated request is
    /// challenged (401); a signed-in user without the permission fails the requirement while remaining authenticated, so
    /// ASP.NET returns 403 (not 401).
    /// </summary>
    public static AuthorizationPolicy BuildPermissionPolicy(string permission) =>
        new AuthorizationPolicyBuilder(SchemeName)
            .RequireAuthenticatedUser()
            .AddRequirements(new StudioBridgePermissionRequirement(permission))
            .Build();
}
