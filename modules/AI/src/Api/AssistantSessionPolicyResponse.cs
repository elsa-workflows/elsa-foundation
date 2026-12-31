using Elsa.AI.Core.Policy;

namespace Elsa.AI.Api;

/// <summary>Preview: a session's effective autonomy, its ceiling, the modes a client may request and the policy revision.</summary>
internal sealed record AssistantSessionPolicyResponse(
    string AutonomyMode,
    string MaxAutonomyMode,
    IReadOnlyCollection<string> AllowedAutonomyModes,
    long Revision)
{
    public static AssistantSessionPolicyResponse From(AssistantSessionPolicyState state) => new(
        state.Policy.AutonomyMode.ToWireName(),
        state.Policy.MaxAutonomyMode.ToWireName(),
        state.Policy.AllowedAutonomyModes.Select(x => x.ToWireName()).ToList(),
        state.Revision);
}
