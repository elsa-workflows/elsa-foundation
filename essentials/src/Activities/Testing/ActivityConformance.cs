using System.Text.Json;

namespace Elsa.Activities.Testing;

/// <summary>A factory and script for testing an activity against its execution contract.</summary>
public sealed record ActivityScenario<T>(Func<T> Create, Func<ActivityScenarioRun<T>, Task> Run) where T : class, IActivity;

/// <summary>Runs standalone activity scenarios with fresh instances, persisted JSON state and deterministic replay.</summary>
public static class ActivityConformance
{
    /// <summary>Throws when a callback, scheduling rule or state migration violates the contract.</summary>
    public static async Task Check<T>(ActivityScenario<T> scenario) where T : class, IActivity
    {
        ArgumentNullException.ThrowIfNull(scenario);
        var run = new ActivityScenarioRun<T>(scenario.Create);
        await scenario.Run(run);
        run.VerifyCoverage();
    }
}

/// <summary>Inputs to the next composite callback, including changes made between turns.</summary>
public sealed record CompositeInputs(
    IReadOnlyDictionary<string, IReadOnlyList<string>> Slots,
    IReadOnlyDictionary<string, JsonElement> Inputs,
    JsonElement? Structure = null,
    string? StartAt = null);

/// <summary>Runs the callbacks in one conformance scenario and carries forward their recorded state.</summary>
public sealed class ActivityScenarioRun<T> where T : class, IActivity
{
    private readonly Func<T> _create;
    private readonly HashSet<T> _instances = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, HashSet<string?>> _paths = new(StringComparer.Ordinal);
    private IReadOnlyList<ChildActivation> _running = [];
    private int _compositeTurn;
    private int? _stateVersion;
    private readonly HashSet<int> _migrations = [];

    internal ActivityScenarioRun(Func<T> create) => _create = create;

    public JsonElement? State { get; private set; }
    public IReadOnlyList<ChildActivation> Running => _running;

    public Task<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, JsonElement? start = null) =>
        ReplayAsync(activity => activity switch
        {
            ILeafActivity leaf => leaf.ExecuteAsync(context),
            IStatefulActivity waiting => waiting.ExecuteAsync(context, start),
            _ => throw new InvalidOperationException("Use StartComposite for a composite activity.")
        });

    public Task<ActivityTransition> ResumeAsync(ActivityExecutionContext context, JsonElement? payload = null) =>
        ReplayAsync(activity => Require<IStatefulActivity>(activity).ResumeAsync(context, RequireState(), payload));

    public async Task<ActivityTransition?> CancelAsync(ActivityExecutionContext context)
    {
        var actual = await Require<IStatefulActivity>(Fresh()).OnCancelled(context, RequireState());
        var replay = await Require<IStatefulActivity>(Fresh()).OnCancelled(context, RequireState());
        Compare(actual, replay, "Cancellation");
        State = null;
        return actual;
    }

    public ActivityTransition? StartComposite(ActivityExecutionContext context, CompositeInputs inputs) =>
        ReplayComposite(context, inputs, static (activity, composite) => activity.Execute(composite), _running);

    public ActivityTransition? CompleteChild(ActivityExecutionContext context, CompositeInputs inputs, ChildCompleted child) =>
        ReplayComposite(context, inputs, (activity, composite) => activity.OnChildCompleted(composite, child), AfterChild(child.Activation));

    public ActivityTransition? FaultChild(ActivityExecutionContext context, CompositeInputs inputs, ChildFaulted child) =>
        ReplayComposite(context, inputs, (activity, composite) => activity.OnChildFaulted(composite, child), AfterChild(child.Activation));

    /// <summary>Loads a captured older state, runs migration twice and continues from the migrated state.</summary>
    public void MigrateState(int fromVersion, JsonElement from)
    {
        JsonElement Migrate(T activity) => activity switch
        {
            CompositeActivity composite => composite.MigrateState(fromVersion, Copy(from)!.Value),
            IStatefulActivity waiting => waiting.MigrateState(fromVersion, Copy(from)!.Value),
            _ => throw new InvalidOperationException("A leaf activity has no state to migrate.")
        };

        var actual = Migrate(Fresh());
        Compare(actual, Migrate(Fresh()), "State migration");
        State = Copy(actual);
        _migrations.Add(fromVersion);
    }

    internal void VerifyCoverage()
    {
        if (_instances.Count == 0)
            throw new InvalidOperationException("The scenario did not execute any activity callbacks.");

        if (_stateVersion > 1 && !_migrations.Contains(_stateVersion.Value - 1))
            throw new InvalidOperationException($"Supply a state migration from version {_stateVersion.Value - 1}.");
    }

    private async Task<ActivityTransition> ReplayAsync(Func<T, ValueTask<ActivityTransition>> invoke)
    {
        var actual = await invoke(Fresh());
        Compare(actual, await invoke(Fresh()), "Activity transition");
        State = Copy(actual.State);
        return actual;
    }

    private ActivityTransition? ReplayComposite(ActivityExecutionContext context, CompositeInputs inputs,
        Action<CompositeActivity, CompositeContext> invoke, IReadOnlyList<ChildActivation> running)
    {
        _compositeTurn++;
        var actual = RunCallback();
        var replay = RunCallback();
        Compare(actual.State, replay.State, "Composite state");
        Compare(actual.Commands, replay.Commands, "Composite commands");
        Compare(actual.Running, replay.Running, "Running children");
        Compare(actual.Transition, replay.Transition, "Composite transition");

        foreach (var child in actual.Scheduled)
        {
            var iteration = Require<CompositeActivity>(Fresh()).IterationOf(Copy(actual.State), child);
            var replayed = Require<CompositeActivity>(Fresh()).IterationOf(Copy(replay.State), child);
            Compare(iteration, replayed, "Child iteration path");

            if (!_paths.TryGetValue(child.Child, out var paths))
                _paths.Add(child.Child, paths = new HashSet<string?>(StringComparer.Ordinal));

            if ((paths.Count > 0 && (iteration is null || paths.Contains(null))) || !paths.Add(iteration))
                throw new InvalidOperationException($"Child '{child.Child}' reused an iteration path.");
        }

        State = Copy(actual.State);
        _running = actual.Running;
        return actual.Transition;

        RecordingCompositeContext RunCallback()
        {
            var activity = Require<CompositeActivity>(Fresh());
            var recorder = new RecordingCompositeContext(context.ActivityId, inputs, Copy(State), running, _compositeTurn);
            invoke(activity, recorder);
            return recorder;
        }
    }

    private IReadOnlyList<ChildActivation> AfterChild(string activation)
    {
        if (!_running.Any(child => child.Activation == activation))
            throw new InvalidOperationException($"Child activation '{activation}' is not running.");
        return _running.Where(child => child.Activation != activation).ToArray();
    }

    private T Fresh()
    {
        var activity = _create();
        if (activity is null || !_instances.Add(activity))
            throw new InvalidOperationException("The factory must return a fresh activity for every callback.");
        var version = activity switch
        {
            CompositeActivity composite => composite.StateVersion,
            IStatefulActivity waiting => waiting.StateVersion,
            _ => 1
        };
        if (version < 1 || _stateVersion is { } known && known != version)
            throw new InvalidOperationException("StateVersion must be positive and stable across activations.");
        _stateVersion = version;
        return activity;
    }

    private JsonElement RequireState() =>
        Copy(State) ?? throw new InvalidOperationException("The scenario has no state to resume.");

    private static TContract Require<TContract>(T activity) where TContract : class, IActivity =>
        activity as TContract ?? throw new InvalidOperationException($"The scenario requires {typeof(TContract).Name}.");

    private static JsonElement? Copy(JsonElement? element) =>
        element is { } value ? JsonSerializer.Deserialize<JsonElement>(value.GetRawText()) : null;

    private static void Compare<TValue>(TValue actual, TValue replayed, string description)
    {
        if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(actual), JsonSerializer.SerializeToElement(replayed)))
            throw new InvalidOperationException($"{description} changed during replay.");
    }
}
