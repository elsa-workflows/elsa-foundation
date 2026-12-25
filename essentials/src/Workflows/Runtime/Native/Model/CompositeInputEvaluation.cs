using System.Text.Json.Nodes;

namespace Kernel.Native;

internal sealed record NativeCompositeInputRead(string Key, JsonNode? Value);
internal sealed record NativeCompositeInputPass(IReadOnlyList<NativeCompositeInputRead> Prefix, ChildCompleted? CompletedChild);

internal sealed partial class Burst
{
    internal bool CanStageCompositeInputs(Frame frame, Node node) =>
        options.RepeatableRegisteredInputs && frame.SelectiveRetry && frame.Parent is not null &&
        node.Type == typeof(HostedComposite) && node.CompositeVariables is not { Count: > 0 };

    private bool CanRetryInputEvaluation(Frame frame, Node node) =>
        frame.InputEvaluation?.Composite is not { } pass
            ? CanRetainUnfinishedInputs(frame, node)
            : CanStageCompositeInputs(frame, node) &&
              pass.Prefix.All(read => node.Inputs.ContainsKey(read.Key)) &&
              (pass.CompletedChild is not { } child ||
               node.Children.Any(candidate => candidate.Id == child.Node));

    internal bool RetainCompositeInputs(Frame frame, NativeCompositeInputPass pass)
    {
        if (!Live(frame) || !InterventionParent(frame) ||
            _s.Frames.Values.Any(child => child.Parent == frame.Id) ||
            _s.Agenda.Any(work => work.Parent == frame.Id || work.Frame == frame.Id) ||
            _s.Waits.Values.Any(wait => wait.Frame == frame.Id)) return false;

        PinRecoveryIdentity(frame);
        frame.InputEvaluation = NativeInputEvaluation.ForComposite(frame.OperationKey!, pass);
        return true;
    }
}

public sealed partial class CompositeContext
{
    private CompositeInputReads? _compositeInputReads;

    internal bool CanStageCompositeInputs => _burst.CanStageCompositeInputs(_frame, Node);
    internal bool HasPendingCompositeInputs => _frame.InputEvaluation?.Composite is not null;

    internal void BeginCompositeInputs(ChildCompleted? child)
    {
        var pending = _frame.InputEvaluation;
        _compositeInputReads = new CompositeInputReads(pending?.Composite, child, RawState);
        // Consume this exact input pass provisionally. A new failure below retains its expanded prefix.
        // Authored faults after successful input evaluation must still follow the normal incident policy.
        if (pending?.Composite is not null) _frame.InputEvaluation = pending with { Completed = true, Composite = null };
    }

    internal bool RetainCompositeInputs(NativeExpressionException failure) =>
        _compositeInputReads?.Retained(failure, RawState) is { } pass && _burst.RetainCompositeInputs(_frame, pass);

    /// <summary>Keeps successful reads in callback order so a repaired condition cannot change an earlier selection.</summary>
    private sealed class CompositeInputReads(NativeCompositeInputPass? previous, ChildCompleted? child, JsonNode? state)
    {
        private readonly JsonNode? _state = state?.DeepClone();
        private readonly List<NativeCompositeInputRead> _reads = [];
        private NativeExpressionException? _failure;

        internal JsonNode? Read(string key, Func<JsonNode?> evaluate)
        {
            if (_reads.Count < (previous?.Prefix.Count ?? 0))
            {
                var saved = previous!.Prefix[_reads.Count];
                if (saved.Key != key) throw new InvalidOperationException("The composite input evaluation order changed.");
                _reads.Add(saved);
                return saved.Value?.DeepClone();
            }

            try
            {
                var value = evaluate();
                _reads.Add(new(key, value?.DeepClone()));
                return value;
            }
            catch (NativeExpressionException failed)
            {
                _failure = failed;
                throw;
            }
        }

        internal NativeCompositeInputPass? Retained(NativeExpressionException failure, JsonNode? state) =>
            !ReferenceEquals(_failure, failure) || !JsonNode.DeepEquals(_state, state) ||
            (child is null ? state is not null : state is null)
                ? null
                // Without the child's result: a loop's callback never reads it, and the state may not be where the result is kept.
                : new(_reads, child is null ? null : child with { Result = null });
    }
}
