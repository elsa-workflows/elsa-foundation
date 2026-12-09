using System.Text.Json;

namespace Elsa.Activities.Testing;

internal sealed class RecordingCompositeContext(
    string activityId, CompositeInputs inputs, JsonElement? state, IReadOnlyList<ChildActivation> running, int turn)
    : CompositeContext
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private readonly List<ChildActivation> _running = [.. running];

    internal JsonElement? State { get; private set; } = state;
    internal List<JsonElement> Commands { get; } = [];
    internal List<ChildActivation> Scheduled { get; } = [];
    internal ActivityTransition? Transition { get; private set; }

    public override string ActivityId => activityId;
    public override IReadOnlyList<ChildActivation> Running => _running.ToArray();
    public override string? StartAt => inputs.StartAt;

    public override IReadOnlyList<string> Children(string slot) => inputs.Slots.GetValueOrDefault(slot) ?? [];
    public override T? Structure<T>() where T : default => inputs.Structure is { } value ? value.Deserialize<T>(Options) : default;
    public override JsonElement? Input(string key) => inputs.Inputs.TryGetValue(key, out var value) ? value : null;
    public override T? GetState<T>() where T : default => State is { } value ? value.Deserialize<T>(Options) : default;
    public override void SetState<T>(T value) => State = JsonSerializer.SerializeToElement(value, Options);

    public override void Schedule(string child, string? tag = null, IReadOnlyDictionary<string, JsonElement>? variables = null)
    {
        if (!inputs.Slots.Values.Any(children => children.Contains(child, StringComparer.Ordinal)))
            throw new InvalidOperationException($"'{child}' is not a child of this composite.");

        var activation = new ChildActivation(
            $"{turn}:{Scheduled.Count}", child, tag, variables ?? new Dictionary<string, JsonElement>());
        Scheduled.Add(activation);
        _running.Add(activation);
        Commands.Add(JsonSerializer.SerializeToElement(new { Kind = "schedule", activation.Child, activation.Tag, activation.Variables }));
    }

    public override void Cancel(string activation)
    {
        if (_running.RemoveAll(child => child.Activation == activation) == 0)
            throw new InvalidOperationException($"Child activation '{activation}' is not running.");
        Commands.Add(JsonSerializer.SerializeToElement(new { Kind = "cancel", Activation = activation }));
    }

    public override void Complete(string outcome = "Done", JsonElement? result = null)
    {
        _running.Clear();
        Transition = new(ActivityTransitionKind.Complete, result, outcome);
        Commands.Add(JsonSerializer.SerializeToElement(Transition));
    }

    public override void Fault(ActivityFault fault)
    {
        _running.Clear();
        Transition = new(ActivityTransitionKind.Fault, Fault: fault);
        Commands.Add(JsonSerializer.SerializeToElement(Transition));
    }

    public override void Record(JsonElement entry) =>
        Commands.Add(JsonSerializer.SerializeToElement(new { Kind = "record", Entry = entry }));
}
