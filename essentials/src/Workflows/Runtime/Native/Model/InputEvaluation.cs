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
    internal const int CompositeVersion = 2;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NativeCompositeInputPass? Composite { get; init; }

    internal static NativeInputEvaluation BeforeInputs(string operation) => new(1, EvaluationId(operation));
    internal static NativeInputEvaluation ForComposite(string operation, NativeCompositeInputPass pass) =>
        new(CompositeVersion, EvaluationId(operation)) { Composite = pass };
    internal static bool CompositePresent(NativeState state) =>
        state.Frames.Values.Any(frame => frame.InputEvaluation?.Version == CompositeVersion) ||
        state.Retries?.Values.Any(receipt => receipt?.Source?.InputEvaluation?.Version == CompositeVersion) == true;

    internal static bool Present(NativeState state) =>
        state.Frames.Values.Any(frame => frame.InputEvaluation is not null) ||
        state.Retries?.Values.Any(receipt => receipt?.Source?.InputEvaluation is not null) == true;

    internal static void Validate(Frame frame)
    {
        if (frame.InputEvaluation is not { } evaluation) return;
        if (evaluation.Version is not (1 or CompositeVersion))
            throw new NotSupportedException("Unsupported native input evaluation version.");
        if (!frame.SelectiveRetry || frame.Parent is null || frame.RecoveryStateful ||
            string.IsNullOrEmpty(frame.OperationKey) || evaluation.Id != EvaluationId(frame.OperationKey) ||
            frame.RecoveryMaterial is null || !evaluation.Completed && frame.Intervention is null ||
            (evaluation.Version == 1
                ? evaluation.Composite is not null || evaluation.Completed != (frame.RecoveryInputs is not null)
                : !ValidComposite(frame, evaluation)))
            throw new InvalidOperationException("Invalid native input evaluation ownership.");
    }

    private static bool ValidComposite(Frame frame, NativeInputEvaluation evaluation) =>
        frame.RecoveryInputs is null && (evaluation.Completed
            ? evaluation.Composite is null && frame.Intervention is null
            : evaluation.Composite is { Prefix: { } reads } pass &&
              reads.All(read => read is { Key.Length: > 0 }) &&
              (pass.CompletedChild is null
              ? frame.State is null
              : pass.CompletedChild is { Frame.Length: > 0, Node.Length: > 0, Outcome.Length: > 0, Faulted: false } child &&
                child.Frame != frame.Id && frame.State is not null));

    private static string EvaluationId(string operation) => operation + "/inputs";
}
