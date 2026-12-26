namespace Elsa.Foundation.Identity.Core.Authorization;

/// <summary>
/// The one permission name that is not owned by any domain.
/// </summary>
/// <remarks>
/// <see cref="All"/> is the wildcard every endpoint accepts in addition to its own permission, so it
/// is the only name that genuinely belongs to the shared endpoint security convention rather than to
/// a domain. <c>EndpointPermissionPolicy</c> (<c>Elsa.Foundation.Identity</c>) composes it.
/// Every other permission name belongs to a domain, which contributes it to the permission catalog.
/// </remarks>
public static class PermissionNames
{
    /// <summary>The all-access wildcard permission.</summary>
    public const string All = "*";
}
