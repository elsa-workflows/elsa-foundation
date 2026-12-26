
namespace Elsa.AI.Core.Policy;

/// <summary>
/// Preview: reads and conditionally changes a session's acknowledged autonomy policy.
/// </summary>
/// <remarks>
/// The update is supported only when the installed session store owns the policy revision and the lifecycle
/// services that admit work under that policy participate with the same owner. Otherwise every call returns
/// <see cref="AssistantSessionPolicyOutcome.Unsupported"/> and no shadow policy state is created. A change refuses an
/// undefined mode, then a closed or expired session, then a stale expected revision, then a busy session; it then
/// clamps the requested mode to the current ceiling, replaces only the autonomy mode and increments the revision
/// only on a real change.
/// </remarks>
public interface IAssistantSessionPolicyService
{
    Task<AssistantSessionPolicyResult> GetAsync(string sessionId, string actorId, string tenantId, CancellationToken cancellationToken = default);

    Task<AssistantSessionPolicyResult> ChangeAutonomyAsync(AssistantSessionAutonomyChangeRequest request, CancellationToken cancellationToken = default);
}
