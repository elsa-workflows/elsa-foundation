using System.Security.Claims;
using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Workflows.Runtime.Api.Authorization;

internal static class SessionRoles
{
    /// <summary>The roles that only the session of this request has, so that a live check of the stored user counts them too.</summary>
    public static string[] Of(ClaimsPrincipal normalized) =>
        normalized.FindAll(IdentityClaimTypes.SessionRole).Select(claim => claim.Value).ToArray();
}
