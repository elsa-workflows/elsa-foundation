using System.Runtime.CompilerServices;
using Elsa.AI.Core.Context;
using Elsa.AI.Core;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Tools;

namespace Elsa.AI.Context;

/// <summary>
/// The engine's private record of which owner-unavailable context outcomes are genuine (spec 1193, story 5).
/// </summary>
/// <remarks>
/// <para>A diagnostic counts as an owner-unavailable refusal only if <c>CollectAssistantContext</c> recorded that exact instance,
/// returned by an installed <see cref="IAssistantContextProvider"/> under its own descriptor id. Any other event
/// handler can add diagnostics to the public <see cref="AssistantContextCollecting.Diagnostics"/> collection, but it cannot
/// produce a recorded instance, so a forged marker is cleared and the refusal stays an ordinary incomplete-context failure.</para>
/// </remarks>
internal static class AssistantContextOwnerMarkers
{
    private static readonly ConditionalWeakTable<AssistantContextCollecting, HashSet<AssistantContributionDiagnostic>> Recorded = new();

    internal static void Record(AssistantContextCollecting collecting, AssistantContributionDiagnostic diagnostic) =>
        Recorded.GetValue(collecting, _ => new HashSet<AssistantContributionDiagnostic>(ReferenceEqualityComparer.Instance)).Add(diagnostic);

    /// <summary>Whether this exact diagnostic is a recorded source marker with an owner code.</summary>
    internal static bool IsRecorded(AssistantContextCollecting collecting, AssistantContributionDiagnostic diagnostic) =>
        Recorded.TryGetValue(collecting, out var recorded) && recorded.Contains(diagnostic) && AssistantToolAccess.IsOwnerUnavailable(diagnostic);

    internal static AssistantError Unavailable(string code) => new(code, AssistantToolAccess.OwnerUnavailableMessage, 503);
}
