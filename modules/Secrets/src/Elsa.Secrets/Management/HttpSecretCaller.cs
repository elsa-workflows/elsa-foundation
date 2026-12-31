using System.Security.Claims;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core.Management;
using Microsoft.AspNetCore.Http;

namespace Elsa.Secrets.Management;

internal sealed class HttpSecretCaller(IHttpContextAccessor http, NormalizedPrincipalValidator principals) : ISecretCaller
{
    public string? ActorId => http.HttpContext is { } request && principals.TryGetNormalizedPrincipal(request.User, out var caller)
        ? (caller.FindFirst(IdentityClaimTypes.UserId) ?? caller.FindFirst(ClaimTypes.NameIdentifier) ?? caller.FindFirst("sub"))?.Value
        : null;
}
