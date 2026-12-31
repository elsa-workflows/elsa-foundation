using System.Security.Claims;
using Elsa.AI.Core.Sessions;

namespace Elsa.AI.Api.Authorization;

/// <summary>
/// Reads the user and the tenant that the caller's sessions, proposals and audit events belong to. A caller without either claim
/// owns nothing. Never replace a missing claim with a default, or different users would share one identity (issue #374).
/// </summary>
internal static class AssistantCaller
{
    public static AssistantSessionOwner? FindAssistantCaller(this ClaimsPrincipal user)
    {
        var actorId = user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? user.FindFirst("sub")?.Value ?? user.Identity?.Name;
        var tenantId = user.FindFirst("elsa.identity.tenant_id")?.Value ?? user.FindFirst("tenant_id")?.Value;
        return string.IsNullOrWhiteSpace(actorId) || string.IsNullOrWhiteSpace(tenantId) ? null : new(actorId, tenantId);
    }

    public static AssistantSessionOwner RequireAssistantCaller(this ClaimsPrincipal user) => user.FindAssistantCaller()
        ?? throw new AssistantRefusedException(new("assistant.actor.unresolved", "The current principal does not carry a resolvable actor or tenant identity.", 403));
}
