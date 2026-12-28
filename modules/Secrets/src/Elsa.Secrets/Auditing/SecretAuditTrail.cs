using System.Security.Claims;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core.Auditing;
using Microsoft.AspNetCore.Http;

namespace Elsa.Secrets.Auditing;

/// <summary>Writes one audit record per secret operation, whether it succeeds or throws.</summary>
internal sealed class SecretAuditTrail(ISecretAuditSink sink, IHttpContextAccessor http, NormalizedPrincipalValidator principals, TimeProvider timeProvider)
{
    public ValueTask RecordAsync(string tenantId, string operation, string secretName, string outcome, string? reason, CancellationToken cancellationToken) =>
        sink.RecordAsync(new SecretOperationAuditRecord(operation, secretName, outcome, timeProvider.GetUtcNow(), tenantId, ActorId, reason), cancellationToken);

    private string? ActorId => http.HttpContext is { } request && principals.TryGetNormalizedPrincipal(request.User, out var caller)
        ? (caller.FindFirst(IdentityClaimTypes.UserId) ?? caller.FindFirst(ClaimTypes.NameIdentifier) ?? caller.FindFirst("sub"))?.Value
        : null;

    // Only the exception type name is recorded, so no secret material can leak into the audit trail.
    public async ValueTask<T> RecordFailureAsync<T>(string tenantId, string operation, string secretName, Func<ValueTask<T>> action, CancellationToken cancellationToken)
    {
        try
        {
            return await action();
        }
        catch (Exception exception)
        {
            await RecordAsync(tenantId, operation, secretName, "failed", exception.GetType().Name, cancellationToken);
            throw;
        }
    }
}
