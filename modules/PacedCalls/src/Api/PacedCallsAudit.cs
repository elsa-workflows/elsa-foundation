using System.Security.Claims;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Core.Security;
using Elsa.Foundation.Identity.Security;
using Elsa.PacedCalls.Core;
using Microsoft.AspNetCore.Http;

namespace Elsa.PacedCalls.Api;

/// <summary>Records who changed what. Called after the change, so an event means that it happened.</summary>
internal sealed class PacedCallsAudit(AuditEventPublisher audit, IHttpContextAccessor contexts)
{
    public Task EndpointChangedAsync(string action, string endpoint) => PublishAsync(action, endpoint, []);

    /// <summary>Names the run and the endpoint, because the call itself is gone once its workflow has the result.</summary>
    public Task CallChangedAsync(string action, WaitingCall call) =>
        PublishAsync(action, call.Id, new() { ["WorkflowExecutionId"] = call.RunId, ["Endpoint"] = call.Endpoint });

    private Task PublishAsync(string action, string target, Dictionary<string, string> detail)
    {
        var context = contexts.HttpContext!;
        var user = context.User;
        detail["RequestId"] = context.TraceIdentifier;
        return audit.PublishAsync(AuditEventCategory.Operation, action, AuditEventOutcome.Success,
            user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub") ?? "unidentified",
            target, user.FindFirstValue(IdentityClaimTypes.TenantId), detail);
    }
}
