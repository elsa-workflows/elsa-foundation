using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json.Nodes;
using Contract = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model;

/// <summary>An attempt of the activity is not safe to repeat, as an installed activity declares it.</summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class ExternalAttribute : Attribute;

/// <summary>The activity reads or writes the labels of its run, as an installed activity declares it.</summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class WorkflowStateAttribute : Attribute;

internal readonly record struct Unit;

/// <summary>What a test activity knows about its run, and the host services the test gives it.</summary>
internal class TestContext
{
    internal TestContext(NativeHostedCall call, NativeHttpOptions? http, CancellationToken cancellationToken) =>
        (Call, Http, CancellationToken) = (call, http, cancellationToken);

    internal TestContext(TestContext context) : this(context.Call, context.Http, context.CancellationToken) { }

    internal NativeHostedCall Call { get; }
    internal NativeHttpOptions? Http { get; }
    public Contract.ActorRef Instance => new(Call.Instance);
    public string FrameId => Call.Frame;
    public string NodeId => Call.Node;
    public int Attempt => Call.Attempt;
    public string IterationPath => Call.IterationPath;
    public string EffectKey => Call.EffectKey;
    public CancellationToken CancellationToken { get; }
    public INativeStepState? WorkflowState => Call.ActivationWorkflowState;
}

internal sealed class StartContext<TTrigger> : TestContext
{
    private readonly RegisteredWaitCallback _callback;
    internal StartContext(TestContext context, RegisteredWaitCallback callback) : base(context) => _callback = callback;

    /// <summary>Whether this activation is the run's start trigger being delivered.</summary>
    public bool TryGetTrigger(out TTrigger trigger)
    {
        trigger = _callback.IsTriggerDelivery ? Values.To<TTrigger>(_callback.Payload)! : default!;
        return _callback.IsTriggerDelivery;
    }
}

internal sealed class ResumeContext<TState, TTrigger> : TestContext
{
    internal ResumeContext(TestContext context, RegisteredWaitCallback callback) : base(context) =>
        (State, Trigger) = (Values.To<TState>(callback.State)!, Values.To<TTrigger>(callback.Payload)!);

    public TState State { get; }
    public TTrigger Trigger { get; }
}

/// <summary>A step written for the engine's checks. The engine runs it as it runs an activity that a module installs.</summary>
internal abstract class TestActivity
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Inputs = new();

    internal abstract ValueTask<Transition> RunAsync(TestContext context);

    /// <summary>The results a capture leaves unwritten when the activity gives none.</summary>
    internal virtual IReadOnlyList<string>? PreserveAbsentCaptures => null;

    /// <summary>Runs a test activity on a host that runs the shipped activities too.</summary>
    public static ValueTask<Transition> RunAsync(NativeHostedCall call, CancellationToken cancellationToken) => RunAsync(call, null, cancellationToken);

    /// <summary>Creates the activity a node names, gives it its inputs and runs it.</summary>
    internal static ValueTask<Transition> RunAsync(NativeHostedCall call, NativeHttpOptions? http, CancellationToken cancellationToken)
    {
        // Nothing here acts on the notice that a wait was cancelled.
        if (call.WaitCallback is { Cancelled: true }) return new(new Transition(TransitionKind.Complete));
        var type = (Type)call.ActivationRegistration!;
        var activity = (TestActivity)Activator.CreateInstance(type)!;
        foreach (var input in Inputs.GetOrAdd(type, t => [.. t.GetProperties().Where(property => property.IsDefined(typeof(InputAttribute)))]))
            if (call.Inputs.FirstOrDefault(value => string.Equals(value.Key, input.Name, StringComparison.OrdinalIgnoreCase)) is { Key: not null } bound)
                input.SetValue(activity, Values.To(bound.Value, input.PropertyType));
        return activity.RunAsync(new TestContext(call, http, cancellationToken));
    }

    protected static Transition Fault(string code, string message) => new(TransitionKind.Fault, Fault: new ActivityFault(code, message));
}

internal abstract class Activity<TResult> : TestActivity
{
    protected abstract ValueTask<Transition> ExecuteAsync(TestContext context);
    internal sealed override ValueTask<Transition> RunAsync(TestContext context) => ExecuteAsync(context);

    protected static Transition Complete(TResult result, string outcome = "Done") => new(TransitionKind.Complete, Values.From(result), outcome);
    protected static Transition Cancel(string reason) => new(TransitionKind.Cancel, Outcome: "Cancelled", Fault: new ActivityFault("cancelled", reason));
}

internal abstract class Activity : Activity<JsonNode?>
{
    protected static Transition Complete(string outcome = "Done") => new(TransitionKind.Complete, null, outcome);
}

/// <summary>An activity that waits: it suspends with a state and triggers, and a new instance of it resumes.</summary>
internal abstract class StatefulActivity<TResult, TState, TTrigger> : TestActivity
{
    protected abstract ValueTask<Transition> ExecuteAsync(StartContext<TTrigger> context);
    protected abstract ValueTask<Transition> ResumeAsync(ResumeContext<TState, TTrigger> context);

    internal sealed override ValueTask<Transition> RunAsync(TestContext context) => context.Call.WaitCallback is { State: not null } callback
        ? ResumeAsync(new ResumeContext<TState, TTrigger>(context, callback))
        : ExecuteAsync(new StartContext<TTrigger>(context, context.Call.WaitCallback!));

    protected static Transition Complete(TResult result, string outcome = "Done") =>
        new(TransitionKind.Complete, result is Unit ? null : Values.From(result), outcome);
    protected static Transition Suspend(TState state, params Trigger[] triggers) => new(TransitionKind.Suspend, State: Values.From(state), Triggers: triggers);
}

internal static partial class TestWf
{
    /// <summary>A node that runs a <see cref="TestActivity"/>, or one of the engine's own steps and containers.</summary>
    public static Node Node<T>(string id, params (string Input, Binding Value)[] inputs) => Bind(Create(id, typeof(T)), inputs);

    /// <summary>A node that runs a <see cref="TestActivity"/> as a background job.</summary>
    public static Node Job<T>(string id, TimeSpan? timeout = null, params (string Input, Binding Value)[] inputs) where T : TestActivity =>
        Bind(Job(id, typeof(T), timeout), inputs);

    public static Node Job(string id, Type type, TimeSpan? timeout) => Create(id, type, new(), timeout);

    /// <summary>A background job that completes with <paramref name="timeoutOutcome"/> after its activity's own time limit.</summary>
    public static Node Job<T>(string id, long timeLimitMilliseconds, string timeoutOutcome) where T : TestActivity =>
        Create(id, typeof(T), new(DefaultTimeoutMilliseconds: timeLimitMilliseconds, TimeoutOutcome: timeoutOutcome));

    internal static Node Job(string id, Type type, NativeBackgroundPlacement placement) => Create(id, type, placement);

    /// <summary>Whether <paramref name="node"/> runs <typeparamref name="T"/>.</summary>
    public static bool Runs<T>(this Node node) => (node.Hosted?.ActivationRegistration as Type ?? node.Type) == typeof(T);

    /// <summary>The name of the activity that <paramref name="node"/> runs.</summary>
    public static string ActivityName(this Node node) => node.Hosted?.Activity ?? node.Type.Name;

    private static Node Bind(Node node, (string Input, Binding Value)[] inputs)
    {
        foreach (var (input, value) in inputs) node.Inputs[input] = value;
        return node;
    }

    private static Node Create(string id, Type type, NativeBackgroundPlacement? background = null, TimeSpan? timeout = null)
    {
        if (!typeof(TestActivity).IsAssignableFrom(type)) return new Node(id, type);
        return new Node(id, typeof(RegisteredLeaf))
        {
            JobTimeout = timeout,
            Hosted = new HostedActivityRef(type.FullName!, type.IsDefined(typeof(ExternalAttribute)))
            {
                ActivationRegistration = type,
                Waiting = IsStateful(type),
                Background = background,
                AccessesWorkflowState = type.IsDefined(typeof(WorkflowStateAttribute)),
                PreserveAbsentCaptures = ((TestActivity)Activator.CreateInstance(type)!).PreserveAbsentCaptures
            }
        };
    }

    private static bool IsStateful(Type? type)
    {
        for (; type is not null; type = type.BaseType)
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(StatefulActivity<,,>)) return true;
        return false;
    }
}
