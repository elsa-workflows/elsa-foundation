using System.Text.Json;
using System.Collections.Frozen;

namespace Elsa.Activities.Testing;

internal sealed class RecordingCompositeContext(
    string activityId, CompositeInputs inputs, JsonElement? state, IReadOnlyList<ChildActivation> running, int turn,
    bool descendantFaulted, ChildFaulted? childFault)
    : CompositeContext
{
    private readonly List<ChildActivation> _running = [.. running];
    private int _nextActivation;

    internal JsonElement? State { get; private set; } = state;
    internal List<JsonElement> Commands { get; } = [];
    internal ActivityTransition? Transition { get; private set; }
    internal ChildFaulted? DeliveredChildFault { get; } = childFault is null ? null : childFault with { };
    internal bool ReadState { get; private set; }
    internal bool ReplacedState { get; private set; }

    public override string ActivityId => activityId;
    public override string ActivationId => $"activation:{activityId}";
    public override IReadOnlyList<ChildActivation> Running => _running.ToArray();
    public override string? StartAt => inputs.StartAt;

    public override IReadOnlyList<string> Children(string slot) => inputs.Slots.GetValueOrDefault(slot)?.ToArray() ?? [];
    public override T? Structure<T>() where T : default => ActivityValues.FromJson<T>(inputs.Structure);
    public override JsonElement? Input(string key) => inputs.Inputs.TryGetValue(key, out var value) ? value : null;
    public override T? GetState<T>() where T : default
    {
        var value = ActivityValues.FromJson<T>(State);
        ReadState |= !ReplacedState;
        return value;
    }

    public override void SetState<T>(T value)
    {
        ReplacedState = true;
        State = ActivityValues.ToJson(value);
    }

    public override void Schedule(string child, string? tag = null, IReadOnlyDictionary<string, JsonElement>? variables = null) =>
        ScheduleChild(child, tag, variables, retry: false);

    public override void ScheduleForRetry(string child, string? tag = null, IReadOnlyDictionary<string, JsonElement>? variables = null) =>
        ScheduleChild(child, tag, variables, retry: true);

    private void ScheduleChild(string child, string? tag, IReadOnlyDictionary<string, JsonElement>? variables, bool retry)
    {
        if (!inputs.Slots.Values.Any(children => children.Contains(child, StringComparer.Ordinal)))
            throw new InvalidOperationException($"'{child}' is not a child of this composite.");

        var captured = variables?.ToFrozenDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal) ??
            FrozenDictionary<string, JsonElement>.Empty;
        var activation = new ChildActivation($"{turn}:{_nextActivation++}", child, tag, captured);
        _running.Add(activation);
        Commands.Add(JsonSerializer.SerializeToElement(new
        {
            Kind = retry ? "schedule-for-retry" : "schedule",
            activation.Child,
            activation.Tag,
            activation.Variables
        }));
    }

    public override void Cancel(string activation)
    {
        if (_running.RemoveAll(child => child.Activation == activation) == 0)
            throw new InvalidOperationException($"Child activation '{activation}' is not running.");
        Commands.Add(JsonSerializer.SerializeToElement(new { Kind = "cancel", Activation = activation }));
    }

    public override void Complete(string outcome = "Done", JsonElement? result = null) =>
        Finish(new(ActivityTransitionKind.Complete, result?.Clone(), outcome));

    public override void CompleteWithOutcomes(IReadOnlyList<string> outcomes, JsonElement? result = null)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        Finish(new(ActivityTransitionKind.Complete, result?.Clone()) { Outcomes = outcomes.ToArray() });
    }

    private void Finish(ActivityTransition transition)
    {
        _running.Clear();
        Transition = transition;
        Commands.Add(JsonSerializer.SerializeToElement(transition));
    }

    public override bool CompleteIfDescendantFaulted()
    {
        if (!descendantFaulted) return false;
        Finish(new(ActivityTransitionKind.Complete) { Outcomes = [] });
        return true;
    }

    public override void Fault(ActivityFault fault)
    {
        _running.Clear();
        Transition = new(ActivityTransitionKind.Fault, Fault: fault);
        Commands.Add(JsonSerializer.SerializeToElement(Transition));
    }

    public override void PropagateChildFault(ChildFaulted child)
    {
        if (DeliveredChildFault is null || !ReferenceEquals(child, DeliveredChildFault))
            throw new InvalidOperationException("The composite can propagate only the fault delivered to its current callback.");

        // The host's incident strategy decides how the remaining children drain.
        Transition = new(ActivityTransitionKind.Fault, Fault: child.Fault);
        Commands.Add(JsonSerializer.SerializeToElement(new { Kind = "propagate-child-fault", child.Activation, child.Fault }));
    }

    public override void Record(JsonElement entry) =>
        Commands.Add(JsonSerializer.SerializeToElement(new { Kind = "record", Entry = entry }));
}
