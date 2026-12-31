using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Sessions;

namespace Elsa.AI.Api.Sessions;

internal static class AssistantSessionPolicyReadback
{
    /// <summary>The policy in force; null only when the installed session services can't read it back.</summary>
    public static async Task<AssistantSessionPolicyResponse?> ReadBackAsync(this IAssistantSessionPolicyService policies, AssistantSession session, CancellationToken cancellationToken) =>
        await policies.GetAsync(session.Id, session.ActorId, session.TenantId, cancellationToken) is { Outcome: AssistantSessionPolicyOutcome.Succeeded, State: { } state }
            ? AssistantSessionPolicyResponse.From(state)
            : null;
}
