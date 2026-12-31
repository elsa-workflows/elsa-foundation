using System.Security.Claims;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Core.Security;
using Elsa.Foundation.Identity.Security;
using Elsa.PacedCalls.Core;
using Microsoft.AspNetCore.Http;

namespace Elsa.PacedCalls.Api;

/// <summary>
/// Makes a change and records who made it. A change must not stop when the caller goes away: it could be made without a record. When it
/// fails the record says so, because the database may have made it and lost the connection before it could say so.
/// </summary>
internal sealed class PacedCallsAudit(AuditEventPublisher audit, IHttpContextAccessor contexts)
{
    public Task<bool> ChangeEndpointAsync(string action, string endpoint, Func<Task<bool>> change) =>
        ChangeAsync(action, endpoint, change, isChanged => isChanged ? [] : null);

    // Names the run and the endpoint, because the call itself is gone once its workflow has the result.
    public Task<CallChange> ChangeCallAsync(string action, string callId, Func<Task<CallChange>> change) =>
        ChangeAsync(action, callId, change, result =>
            result.Call is { } call ? new() { ["WorkflowExecutionId"] = call.RunId, ["Endpoint"] = call.Endpoint } : null);

    /// <param name="describe">Returns what to record, or <c>null</c> when nothing changed.</param>
    private async Task<T> ChangeAsync<T>(string action, string target, Func<Task<T>> change, Func<T, Dictionary<string, string>?> describe)
    {
        T result;
        try
        {
            result = await change();
        }
        catch (Exception)
        {
            await PublishAsync(action, AuditEventOutcome.Failure, target, []);
            throw;
        }
        if (describe(result) is { } detail) await PublishAsync(action, AuditEventOutcome.Success, target, detail);
        return result;
    }

    private Task PublishAsync(string action, AuditEventOutcome outcome, string target, Dictionary<string, string> detail)
    {
        var context = contexts.HttpContext!;
        var user = context.User;
        detail["RequestId"] = context.TraceIdentifier;
        return audit.PublishAsync(AuditEventCategory.WorkflowOperation, action, outcome,
            user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub") ?? "unidentified",
            target, user.FindFirstValue(IdentityClaimTypes.TenantId), detail);
    }
}
