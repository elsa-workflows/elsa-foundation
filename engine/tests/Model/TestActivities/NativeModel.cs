using System.Text.Json.Nodes;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Model;

/// <summary>External effect observed by the original prototype runner.</summary>
internal sealed record OutboundSending(InstanceInfo Instance, string Frame, string Node, string IterationPath, int Attempt, string EffectKey, OutboundEffect Effect);

internal sealed class NativeOptions : NativeExecutionOptions
{
    public NativeOptions()
    {
        RunRegisteredLeaf = (call, cancellationToken) => TestActivity.RunAsync(call, Http, cancellationToken);
        ReadBackgroundTimeout = TestWf.ReadTimeout;
        HostedComposites = ContainerFixtures.Run(this);
    }

    public NativeHttpOptions? Http { get; init; }

    /// <summary>Gates a background job before it runs (the simulation decides when it completes).</summary>
    public Func<SampleJob, CancellationToken, ValueTask>? Gate { get; init; }
    /// <summary>
    /// Called when an External activity's side effect happens: instance, frame, node, committed attempt, and whether the
    /// turn may have run before (the engine's <see cref="ITurn.Redelivered"/>, friction F-N6).
    /// </summary>
    public Action<InstanceRef, string, string, int, bool>? OnExternal { get; init; }
    /// <summary>
    /// The host's transport for an outbound effect (round 5 C): the instance, frame, node, iteration path and attempt it
    /// belongs to, and the effect with the key the activity put in it. Called where the effect would be sent, inside the
    /// turn, before its commit: at least once.
    /// </summary>
    public Action<OutboundSending>? OnOutbound { get; init; }
    /// <summary>Called when a run ends faulted: the run and its fault.</summary>
    public Action<InstanceRef, JsonNode?>? OnFaulted { get; init; }
}

internal sealed class NativeModel(WorkflowRegistry registry, NativeOptions? options = null) : IExecutionModel, IModelMetadata
{
    public const string ModelKey = NativeExecutionModel.ModelKey;
    public string Key => ModelKey;
    public Type StateType => typeof(NativeState);

    public int StateVersion => 1;
    public object UpgradeState(string state, int fromVersion) =>
        throw new NotSupportedException($"native state has no version {fromVersion}");

    internal WorkflowRegistry Registry => registry;
    internal NativeOptions Options { get; } = options ?? new NativeOptions();

    public static StartSpec Spec(string workflow, string mode = Modes.Balanced, JsonObject? input = null, string? triggerNode = null, JsonNode? trigger = null,
        string? correlationId = null) =>
        new(ModelKey, workflow, Json.Write(new NativeStart(mode, input, triggerNode, trigger) { CorrelationId = correlationId }),
            Ephemeral: mode == Modes.Ephemeral);

    public object CreateState(StartSpec start) => NativeExecutionModel.NewState(start.Input);

    public ValueTask TurnAsync(ITurn turn, CancellationToken cancellationToken) =>
        new Burst(Registry, Options, new LegacyTurn(turn, Options), cancellationToken).RunAsync();

    public bool HandlesMetadata(Message message) => false;
    public ValueTask MetadataAsync(ITurn turn, InstanceStatus status, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    public void TerminateMetadata(object state)
    {
        if (state is NativeState native) LexicalScopes.Terminate(native);
    }
    public bool ProtectsDeletion(object state, long now, SampleClock clock) => false;

    /// <summary>A Background leaf, run as a background job: its inputs were materialized in the turn that started it.</summary>
    public async ValueTask<object?> ExecuteJobAsync(SampleJob job, CancellationToken cancellationToken)
    {
        if (Options.Gate is { } gate) await gate(job, cancellationToken);
        return await NativeExecutionModel.ExecuteBackground(registry, new(job.Instance.Id), job.Arguments, cancellationToken, Options.RunRegisteredLeaf);
    }
}
