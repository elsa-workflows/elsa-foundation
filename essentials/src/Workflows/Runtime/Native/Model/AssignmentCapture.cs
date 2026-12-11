using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kernel.Foundation.Contracts;

namespace Kernel.Native;

/// <summary>The authored declaration selected for history on the published executable.</summary>
public sealed record NativeCapturedVariable(string Key, string Name, bool IsScalar);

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
        var payload = EncodeScalar(value, remaining);
        _assignmentBytes += payload?.Length ?? 0;
        turn.CaptureAssignment(new(selected.Key, activity, policy.RetentionMilliseconds, payload));
    }

    private static byte[]? EncodeScalar(JsonNode? value, int remaining)
    {
        if (remaining <= 0) return null;
        if (value is null) return remaining >= 4 ? "null"u8.ToArray() : null;
        if (value is not JsonValue scalar) return null;

        if (scalar.TryGetValue<JsonElement>(out var parsed))
        {
            var bytes = JsonMarshal.GetRawUtf8Value(parsed);
            return bytes.Length <= remaining ? bytes.ToArray() : null;
        }

        // Every UTF-16 code unit needs at least one byte in JSON, including across surrogate pairs.
        // Check before allocating an encoded representation, then enforce the exact limit including escapes.
        if (scalar.TryGetValue<string>(out var text) && text.Length > remaining - 2) return null;
        var encoded = JsonSerializer.SerializeToUtf8Bytes(scalar);
        return encoded.Length <= remaining ? encoded : null;
    }
}
