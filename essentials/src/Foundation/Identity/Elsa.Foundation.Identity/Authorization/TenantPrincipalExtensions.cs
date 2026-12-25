using System.Security.Claims;
using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Foundation.Identity.Authorization;

public static class TenantPrincipalExtensions
{
    /// <summary>The tenant of a caller that <see cref="RequireTenantAttribute"/> let through.</summary>
    public static string RequireTenantId(this ClaimsPrincipal principal) =>
        principal.FindTenantId() ?? throw new InvalidOperationException("The endpoint reads a tenant but does not carry [RequireTenant].");

    internal static string? FindTenantId(this ClaimsPrincipal principal) =>
        principal.FindFirst(IdentityClaimTypes.TenantId)?.Value is { } tenantId && !string.IsNullOrWhiteSpace(tenantId) ? tenantId : null;
}
