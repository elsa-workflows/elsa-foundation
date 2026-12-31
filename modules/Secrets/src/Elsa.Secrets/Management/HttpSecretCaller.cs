using System.Security.Claims;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core.Management;
using Microsoft.AspNetCore.Http;

namespace Elsa.Secrets.Management;

internal sealed class HttpSecretCaller(
    NormalizedPrincipalValidator validator,
    IHttpContextAccessor http,
    IEnumerable<IPermissionResourceHandler> resourceHandlers,
    IPermissionAuthorizationService? authorization = null) : ISecretCaller
{
    public string? ActorId => Principal is { } principal
        ? (principal.FindFirst(IdentityClaimTypes.UserId) ?? principal.FindFirst(ClaimTypes.NameIdentifier) ?? principal.FindFirst("sub"))?.Value
        : null;

    private ClaimsPrincipal? Principal =>
        http.HttpContext?.User is { } user && validator.TryGetNormalizedPrincipal(user, out var normalized) ? normalized : null;

    public Task<OperationAuthorization> AuthorizeAsync(string permission, string tenantId, string? normalizedName, CancellationToken cancellationToken) =>
        EvaluateAsync(permission, null, tenantId, normalizedName, cancellationToken);

    public Task<OperationAuthorization> AuthorizeIntegrationAsync(string permission, string integrationPermission,
        string tenantId, string normalizedName, CancellationToken cancellationToken) =>
        EvaluateAsync(integrationPermission, permission, tenantId, normalizedName, cancellationToken);

    private async Task<OperationAuthorization> EvaluateAsync(string permission, string? resourcePermission,
        string tenantId, string? normalizedName, CancellationToken cancellationToken)
    {
        if (Principal is not { } principal)
            return OperationAuthorization.AuthenticationRequired;
        if (authorization is null || string.IsNullOrWhiteSpace(tenantId)
            || !principal.FindAll(IdentityClaimTypes.TenantId).Select(claim => claim.Value).SequenceEqual([tenantId], StringComparer.Ordinal))
            return OperationAuthorization.Forbidden;

        var context = new PermissionEvaluationContext(principal, permission, tenantId, normalizedName) { CancellationToken = cancellationToken };
        var decision = await authorization.AuthorizeAsync(context, cancellationToken);
        if (!decision.Succeeded)
            return OperationAuthorization.Forbidden;

        // A registered integration replaces the broad claim. An explicit veto on the secret still wins.
        if (resourcePermission is not null)
        {
            var resource = context with { Permission = resourcePermission };
            foreach (var handler in resourceHandlers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await handler.EvaluateAsync(resource, cancellationToken) is { Succeeded: false })
                    return OperationAuthorization.Forbidden;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return OperationAuthorization.Granted;
    }
}
