using System.Text.Json.Serialization;

namespace Kernel.Native;

public sealed partial class Frame
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal NativeInputEvaluation? InputEvaluation { get; set; }
}

// An activity retry normally carries a completed input snapshot. This record identifies a failed input pass
// that never reached activity entry. Its identity stays with the activation if a later attempt commits inputs.
internal sealed record NativeInputEvaluation(int Version, string Id, bool Completed = false)
{
    internal static NativeInputEvaluation BeforeInputs(string operation) => new(1, EvaluationId(operation));

    internal static bool Present(NativeState state) =>
        state.Frames.Values.Any(frame => frame.InputEvaluation is not null) ||
        state.Retries?.Values.Any(receipt => receipt?.Source?.InputEvaluation is not null) == true;

    internal static void Validate(Frame frame)
    {
        if (frame.InputEvaluation is not { } evaluation) return;
        if (evaluation.Version != 1) throw new NotSupportedException("Unsupported native input evaluation version.");
        if (!frame.SelectiveRetry || frame.Parent is null || frame.RecoveryStateful ||
            string.IsNullOrEmpty(frame.OperationKey) || evaluation.Id != EvaluationId(frame.OperationKey) ||
            frame.RecoveryMaterial is null || evaluation.Completed != (frame.RecoveryInputs is not null) ||
            !evaluation.Completed && frame.Intervention is null)
            throw new InvalidOperationException("Invalid native input evaluation ownership.");
    }

    private static string EvaluationId(string operation) => operation + "/inputs";
}
