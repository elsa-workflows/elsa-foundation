using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Activities.Testing;

/// <summary>A factory and script for testing an activity against its execution contract.</summary>
/// <param name="Create">Creates a fresh activity with its default inputs. Pure probes use it without binding.</param>
/// <param name="Run">Drives the scenario's callbacks and inspects their results.</param>
/// <param name="BindInputs">Binds inputs for each execution callback before the activity runs.</param>
public sealed record ActivityScenario<T>(
    Func<T> Create, Func<ActivityScenarioRun<T>, Task> Run, Action<T, ActivityExecutionContext>? BindInputs = null)
    where T : class, IActivityImplementation;

/// <summary>Runs standalone activity scenarios with fresh instances, persisted JSON state and deterministic replay.</summary>
public static class ActivityConformance
{
    /// <summary>Throws when a callback, scheduling rule or state migration violates the contract.</summary>
    public static async Task Check<T>(ActivityScenario<T> scenario) where T : class, IActivityImplementation
    {
        ArgumentNullException.ThrowIfNull(scenario);
        var run = new ActivityScenarioRun<T>(scenario.Create, scenario.BindInputs);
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
public sealed class ActivityScenarioRun<T> where T : class, IActivityImplementation
{
    private static readonly JsonSerializerOptions ComparisonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly Func<T> _create;
    private readonly Action<T, ActivityExecutionContext>? _bindInputs;
    private readonly HashSet<T> _instances = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, HashSet<string?>> _paths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _livePaths = new(StringComparer.Ordinal);
    private IReadOnlyList<ChildActivation> _running = [];
    private int _compositeTurn;
    private int? _stateVersion;
    private readonly HashSet<int> _migrations = [];
    private int? _pendingMigration;
    private int _callbacks;

    internal ActivityScenarioRun(Func<T> create, Action<T, ActivityExecutionContext>? bindInputs)
    {
        _create = create;
        _bindInputs = bindInputs;
    }

    public JsonElement? State { get; private set; }
    public IReadOnlyList<ChildActivation> Running => _running;

    public Task<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, JsonElement? start = null)
    {
        _pendingMigration = null;
        return ReplayAsync(context, activity => activity switch
        {
            IActivity leaf => leaf.ExecuteAsync(context),
            IStatefulActivity waiting => waiting.ExecuteAsync(context, start),
            _ => throw new InvalidOperationException("Use StartComposite for a composite activity.")
        });
    }

    public async Task<ActivityTransition> ResumeAsync(ActivityExecutionContext context, JsonElement? payload = null)
    {
        var transition = await ReplayAsync(context, activity => Require<IStatefulActivity>(activity).ResumeAsync(context, RequireState(), payload));
        ConsumeMigration();
        return transition;
    }

    public async Task<ActivityTransition?> CancelAsync(ActivityExecutionContext context)
    {
        var actual = Capture(await Require<IStatefulActivity>(Fresh(context)).OnCancelled(context, RequireState()));
        var replay = await Require<IStatefulActivity>(Fresh(context)).OnCancelled(context, RequireState());
        Compare(actual, replay, "Cancellation");
        State = null;
        ConsumeMigration();
        _callbacks++;
        return actual;
    }

    public ActivityTransition? StartComposite(ActivityExecutionContext context, CompositeInputs inputs) =>
        ReplayComposite(context, inputs, static (activity, composite) => activity.Execute(composite), _running);

    public ActivityTransition? CompleteChild(ActivityExecutionContext context, CompositeInputs inputs, ChildCompleted child) =>
        ReplayComposite(context, inputs, (activity, composite) => activity.OnChildCompleted(composite, child), AfterChild(child.Activation), child.Faulted);

    public ActivityTransition? FaultChild(ActivityExecutionContext context, CompositeInputs inputs, ChildFaulted child) =>
        ReplayComposite(context, inputs, static (activity, composite) => activity.OnChildFaulted(composite, composite.DeliveredChildFault!),
            AfterChild(child.Activation), childFault: child);

    public IReadOnlyList<string> StartChildren(JsonElement? structure) =>
        ReplayProbe(activity => activity.StartChildren(Copy(structure)), children => children.ToArray(), "Start children");

    public JsonElement? PrepareRetry(ChildActivation child) =>
        ReplayProbe(activity => activity.PrepareRetry(Copy(State), child), Copy, "Retry preparation");

    public StructureMigration MigrateStructure(StructureMove move) =>
        ReplayProbe(activity => activity.MigrateStructure(move), migration => migration with { State = Copy(migration.State) }, "Structure migration");

    /// <summary>Loads a captured older state, runs migration twice and continues from the migrated state.</summary>
    public void MigrateState(int fromVersion, JsonElement from)
    {
        JsonElement Migrate(T activity) => activity switch
        {
            CompositeActivity composite => composite.MigrateState(fromVersion, Copy(from)!.Value),
            IStatefulActivity waiting => waiting.MigrateState(fromVersion, Copy(from)!.Value),
            _ => throw new InvalidOperationException("A leaf activity has no state to migrate.")
        };

        var actual = Migrate(Fresh()).Clone();
        Compare(actual, Migrate(Fresh()), "State migration");
        State = Copy(actual);
        _pendingMigration = fromVersion;
    }

    internal void VerifyCoverage()
    {
        if (_callbacks == 0)
            throw new InvalidOperationException("The scenario needs an execution, resumption, or cancellation callback.");

        if (_stateVersion > 1 && !_migrations.Contains(_stateVersion.Value - 1))
            throw new InvalidOperationException($"Exercise state migrated from version {_stateVersion.Value - 1} in a callback.");
    }

    private async Task<ActivityTransition> ReplayAsync(ActivityExecutionContext context, Func<T, ValueTask<ActivityTransition>> invoke)
    {
        var actual = await Invoke(Fresh(context));
        Compare(actual, await Invoke(Fresh(context)), "Activity transition");
        State = Copy(actual.State);
        _callbacks++;
        return actual;

        async ValueTask<ActivityTransition> Invoke(T activity)
        {
            var transition = await invoke(activity);
            if (transition.Kind == ActivityTransitionKind.Suspend &&
                (activity is not IStatefulActivity || transition.State is null || transition.Waits is not { Count: > 0 }))
                throw new InvalidOperationException("Only a waiting activity can suspend, with state and at least one wait.");
            return Capture(transition)!;
        }
    }

    private ActivityTransition? ReplayComposite(ActivityExecutionContext context, CompositeInputs inputs,
        Action<CompositeActivity, RecordingCompositeContext> invoke, IReadOnlyList<ChildActivation> running,
        bool descendantFaulted = false, ChildFaulted? childFault = null)
    {
        _compositeTurn++;
        var actual = RunCallback();
        var replay = RunCallback();
        Compare(actual.State, replay.State, "Composite state");
        Compare(actual.Commands, replay.Commands, "Composite commands");
        Compare(actual.Running, replay.Running, "Running children");
        Compare(actual.Transition, replay.Transition, "Composite transition");

        var pathsAfter = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var child in actual.Running)
        {
            var iteration = Require<CompositeActivity>(Fresh()).IterationOf(Copy(actual.State), child);
            var replayed = Require<CompositeActivity>(Fresh()).IterationOf(Copy(replay.State), child);
            Compare(iteration, replayed, "Child iteration path");
            pathsAfter.Add(child.Activation, iteration);

            if (_livePaths.TryGetValue(child.Activation, out var previous))
            {
                if (!StringComparer.Ordinal.Equals(iteration, previous))
                    throw new InvalidOperationException($"Child '{child.Child}' changed its iteration path while running.");
                continue;
            }

            if (!_paths.TryGetValue(child.Child, out var paths))
                _paths.Add(child.Child, paths = new HashSet<string?>(StringComparer.Ordinal));

            if ((paths.Count > 0 && (iteration is null || paths.Contains(null))) || !paths.Add(iteration))
                throw new InvalidOperationException($"Child '{child.Child}' reused an iteration path.");
        }

        State = Copy(actual.State);
        _running = actual.Running;
        _livePaths.Clear();
        foreach (var (activation, path) in pathsAfter)
            _livePaths.Add(activation, path);
        if (actual.ReadState)
            ConsumeMigration();
        else if (actual.ReplacedState)
            _pendingMigration = null;
        _callbacks++;
        return actual.Transition;

        RecordingCompositeContext RunCallback()
        {
            var activity = Require<CompositeActivity>(Fresh(context));
            var recorder = new RecordingCompositeContext(context.ActivityId, inputs, Copy(State), running, _compositeTurn,
                descendantFaulted, childFault);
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

    private T Fresh(ActivityExecutionContext? context = null)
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
        if (context is not null)
            _bindInputs?.Invoke(activity, context);
        return activity;
    }

    private JsonElement RequireState() =>
        Copy(State) ?? throw new InvalidOperationException("The scenario has no state to resume.");

    private void ConsumeMigration()
    {
        if (_pendingMigration is not { } version)
            return;
        _migrations.Add(version);
        _pendingMigration = null;
    }

    private TResult ReplayProbe<TResult>(Func<CompositeActivity, TResult> probe, Func<TResult, TResult> capture, string description)
    {
        var actual = capture(probe(Require<CompositeActivity>(Fresh())));
        Compare(actual, probe(Require<CompositeActivity>(Fresh())), description);
        return actual;
    }

    private static TContract Require<TContract>(T activity) where TContract : class, IActivityImplementation =>
        activity as TContract ?? throw new InvalidOperationException($"The scenario requires {typeof(TContract).Name}.");

    private static JsonElement? Copy(JsonElement? element) =>
        element is { } value ? JsonSerializer.Deserialize<JsonElement>(value.GetRawText()) : null;

    private static ActivityTransition? Capture(ActivityTransition? transition) =>
        transition is null ? null : transition with
        {
            State = Copy(transition.State),
            Result = Copy(transition.Result),
            Outcomes = transition.Outcomes?.ToArray(),
            Waits = transition.Waits?.Select(CaptureWait).ToArray(),
            Effects = transition.Effects?.Select(CaptureEffect).ToArray()
        };

    private static Wait CaptureWait(Wait wait) => wait switch
    {
        Wait.Run run => run with { Request = run.Request with { Input = run.Request.Input?.Clone() } },
        Wait.Work work => work with { Arguments = work.Arguments?.Clone() },
        _ => wait
    };

    private static Effect CaptureEffect(Effect effect) => effect switch
    {
        Effect.Publication publication => publication with { Payload = publication.Payload?.Clone() },
        Effect.DetachedRun run => run with { Request = run.Request with { Input = run.Request.Input?.Clone() } },
        Effect.Response response => response with { Item = response.Item?.Clone() },
        Effect.BodyExit exit => exit with { ComputedSelection = exit.ComputedSelection?.Clone() },
        Effect.BackgroundWork work => work with { Arguments = work.Arguments?.Clone() },
        _ => effect
    };

    private static void Compare<TValue>(TValue actual, TValue replayed, string description)
    {
        if ((actual is null) != (replayed is null) || !JsonElement.DeepEquals(
                JsonSerializer.SerializeToElement(actual, ComparisonOptions), JsonSerializer.SerializeToElement(replayed, ComparisonOptions)))
            throw new InvalidOperationException($"{description} changed during replay.");
    }
}
