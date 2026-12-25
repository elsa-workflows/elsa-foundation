using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Authorization;

namespace Elsa.Studio.Api.Authorization;

/// <summary>
/// Requires the signed-in Studio user to hold <see cref="Permission"/> (ADR 0037, #249). The requirement is only the
/// declaration; the Studio host registers the handler that decides it — allowing anonymously when Studio auth is
/// disabled (demo shell), otherwise asking for a <see cref="StudioBridgeAuthorization.PermissionClaimType"/> claim that
/// <see cref="PermissionKey.Grants">grants</see> the permission, as the backend does. A host that registers no handler
/// never satisfies the requirement, so the endpoint fails closed.
/// </summary>
public sealed class StudioBridgePermissionRequirement : IAuthorizationRequirement
{
    /// <summary>Refuses a malformed permission here, when the endpoint is mapped, instead of on its first request.</summary>
    public StudioBridgePermissionRequirement(string permission)
    {
        PermissionKey.NormalizeRequirement(permission);
        Permission = permission;
    }

    public string Permission { get; }
}
