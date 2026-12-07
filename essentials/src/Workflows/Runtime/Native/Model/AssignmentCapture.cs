using System.Text.Json;
using System.Text.Json.Nodes;
using Kernel.Foundation.Contracts;

namespace Kernel.Native;

/// <summary>The authored declaration selected for history on the published executable.</summary>
public sealed record NativeCapturedVariable(string Key, string Name, string TypeAlias, string CollectionKind);

/// <summary>Positive value-shape policy and limits applied by the host at each assignment.</summary>
public sealed record NativeAssignmentCapturePolicy(int TurnBytes, long RetentionMilliseconds,
    Func<Workflow, NativeCapturedVariable, JsonValueKind, bool> Allows);

internal sealed partial class Burst
{
    private int _assignmentBytes;

    private void CaptureAssignment(NativeAssignmentCapturePolicy policy, NativeCapturedVariable selected, string activity, JsonNode? value)
    {
        var limit = Math.Min(policy.TurnBytes, ActorAssignmentCapture.MaximumTurnBytes);
        if (limit <= 0 || policy.RetentionMilliseconds <= 0 ||
            !policy.Allows(_wf, selected, value?.GetValueKind() ?? JsonValueKind.Null))
            return;

        var remaining = limit - _assignmentBytes;
        byte[]? payload = null;
        if (remaining > 0)
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(value);
            if (json.Length <= remaining)
            {
                _assignmentBytes += json.Length;
                payload = json;
            }
        }

        turn.CaptureAssignment(new(selected.Key, activity, policy.RetentionMilliseconds, payload));
    }
}
