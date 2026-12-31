using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Microsoft.AspNetCore.Http;

namespace Elsa.AI.Api.Authorization;

/// <summary>Admits tools under the same normalized current principal and permission service as domain endpoints.</summary>
internal sealed class HttpAssistantToolAuthorizer(
    IHttpContextAccessor accessor,
    IEnumerable<IPermissionAuthorizationService> authorizationServices) : IAssistantToolAuthorizer
{
    public async Task<AssistantPolicyDecision> AuthorizeAsync(AssistantToolDescriptor tool, string actorId, string tenantId,
        AssistantResourceTarget? target, CancellationToken cancellationToken = default)
    {
        var context = accessor.HttpContext;
        if (context is null || context.User.FindAssistantCaller() != new AssistantSessionOwner(actorId, tenantId))
            return Denied("assistant.tool.actor_denied", "The current authenticated actor and tenant do not own this invocation.");
        if (target is not null && target.ModuleId != tool.ModuleId)
            return Denied("assistant.tool.owner_mismatch", "The tool does not own the prepared resource target.");
        var authorities = authorizationServices.ToList();
        if (authorities.Count != 1)
            return Denied("assistant.tool.authorization_unavailable", "Exactly one current permission authorization service is required.");
        foreach (var permission in tool.RequiredPermissions)
        {
            var result = await authorities[0].AuthorizeAsync(new(context.User, permission, tenantId, target), cancellationToken);
            if (!result.Succeeded)
                return Denied("assistant.tool.permission_denied", "The current principal lacks a required permission for this resource.");
        }
        return new(true, []);
    }

    private static AssistantPolicyDecision Denied(string code, string message) => new(false, [new(code, message)]);
}
