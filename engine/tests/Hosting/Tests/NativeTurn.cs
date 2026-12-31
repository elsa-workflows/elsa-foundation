using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.Model;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;
using Models = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// One turn of the Native execution model, without a foundation: the turn records what the model asks of the engine (its
/// status and output, its labels, the children it starts, the messages it sends), which is all a mapped workflow that runs
/// to its end in one Balanced turn needs. <see cref="ResumeAsync"/> runs the next turn of the instance on the messages it
/// sent itself (a Delay's timer), from its state as the engine would have stored it.
/// </summary>
internal sealed class NativeTurn : Models.ITurn
{
    private int _sent;
    private IReadOnlyDictionary<string, string?>? PriorLabels { get; init; }
    private bool SupportsLabelPair { get; init; } = true;

    private NativeTurn(Models.InstanceInfo instance, IReadOnlyList<ActorCore.Message> inbox, object state, int sent = 0)
    {
        Instance = instance;
        Inbox = inbox;
        State = state;
        _sent = sent;
    }

    public static Task<NativeTurn> StartAsync(Workflow workflow, NativeExecutionOptions? options = null, JsonObject? input = null,
        bool supportsLabelPair = true, string? jobPool = null) =>
        StartAsync(new NativeExecutionModel(new WorkflowRegistry().Add(workflow), options ?? new FixtureNativeOptions()), workflow, input,
            supportsLabelPair: supportsLabelPair, jobPool: jobPool);

    /// <summary>A start of <paramref name="workflow"/> on <paramref name="model"/>, whose registry holds it.</summary>
    public static async Task<NativeTurn> StartAsync(NativeExecutionModel model, Workflow workflow, JsonObject? input = null,
        string mode = Modes.Balanced, string? triggerNode = null, JsonNode? trigger = null,
        Models.WorkflowExecutionSubject? subject = null, bool supportsLabelPair = true, string? testScopeId = null, string? jobPool = null)
    {
        var start = NativeExecutionModel.Start(workflow.Id, mode, input, triggerNode, trigger, workflow.Definition)
            with { ExecutableSelection = workflow.ExecutableSelection };
        var instance = new Models.InstanceInfo(new ActorCore.ActorRef("instance-1"), "tenant", NativeExecutionModel.ModelKey, start.Workflow, null)
        {
            ExecutableSelection = start.ExecutableSelection,
            Subject = subject,
            TestScopeId = testScopeId
        };
        var turn = new NativeTurn(instance, [new ActorCore.Message("start-1", ActorCore.Kinds.Start, start.Input)], model.CreateState(start))
            { SupportsLabelPair = supportsLabelPair, JobPool = jobPool };
        await model.TurnAsync(turn, CancellationToken.None);
        return turn;
    }

    /// <summary>The first turn of <paramref name="start"/> on a model other than the workflows' own.</summary>
    public static async Task<NativeTurn> StartAsync(Models.IExecutionModel model, Models.WorkflowStart start, string? jobPool = null)
    {
        var instance = new Models.InstanceInfo(new ActorCore.ActorRef("instance-1"), "tenant", start.Model, start.Workflow, null);
        var turn = new NativeTurn(instance, [new ActorCore.Message("start-1", ActorCore.Kinds.Start, start.Input)], model.CreateState(start)) { JobPool = jobPool };
        await model.TurnAsync(turn, CancellationToken.None);
        return turn;
    }

    /// <summary>The instance's next turn on <paramref name="model"/>, which may be another host's after a restart: its inbox the messages this turn sent the instance.</summary>
    public async Task<NativeTurn> ResumeAsync(NativeExecutionModel model, IReadOnlyDictionary<string, string?>? priorLabels = null)
    {
        var stored = JsonSerializer.Serialize((NativeState)State);
        var next = new NativeTurn(Instance, [.. Sent.Where(message => message.Target == Instance.Ref).Select(message => message.Message)],
            JsonSerializer.Deserialize<NativeState>(stored)!, _sent) { PriorLabels = priorLabels, SupportsLabelPair = SupportsLabelPair, Memory = Memory, JobPool = JobPool };
        await model.TurnAsync(next, CancellationToken.None);
        return next;
    }

    /// <summary>Loses what this process kept of the instance, as a restart or a move to another host does.</summary>
    public NativeTurn LoseMemory()
    {
        Memory = null;
        return this;
    }

    /// <summary>The instance's next turn on <paramref name="model"/> with <paramref name="messages"/> as its inbox.</summary>
    public Task<NativeTurn> DeliverAsync(NativeExecutionModel model, params ActorCore.Message[] messages) =>
        DeliverAtAsync(model, Now, messages);

    /// <summary>As <see cref="DeliverAsync"/>, with the turn's clock at <paramref name="now"/> (Unix ms).</summary>
    public async Task<NativeTurn> DeliverAtAsync(NativeExecutionModel model, long now, params ActorCore.Message[] messages)
    {
        var stored = JsonSerializer.Serialize((NativeState)State);
        var next = new NativeTurn(Instance, messages, JsonSerializer.Deserialize<NativeState>(stored)!, _sent) { Now = now, SupportsLabelPair = SupportsLabelPair, Memory = Memory, JobPool = JobPool };
        await model.TurnAsync(next, CancellationToken.None);
        return next;
    }

    internal async Task<NativeTurn> DeliverMigratedAsync(NativeExecutionModel model, Workflow target, NativeState checkpoint,
        params ActorCore.Message[] messages)
    {
        var instance = Instance with { Workflow = target.Id, ExecutableSelection = target.ExecutableSelection };
        var restored = JsonSerializer.Deserialize<NativeState>(JsonSerializer.SerializeToElement(checkpoint))!;
        var next = new NativeTurn(instance, messages, restored, _sent) { Now = Now, SupportsLabelPair = SupportsLabelPair, JobPool = JobPool };
        await model.TurnAsync(next, CancellationToken.None);
        return next;
    }

    public ActorCore.ActorStatus Status { get; private set; } = ActorCore.ActorStatus.Running;
    public JsonNode? Output { get; private set; }
    /// <summary>The part of the output that the run's terminal record may hold, when the model leaves some of it out.</summary>
    public JsonNode? RecordedOutput { get; private set; }
    /// <summary>The status detail the model set: a fault's code when the instance faulted.</summary>
    public string? SubStatus { get; private set; }
    public Dictionary<string, string?> Labels { get; } = new(StringComparer.Ordinal);
    public List<(Models.WorkflowStart Start, bool Detached)> Children { get; } = [];
    public List<(ActorCore.ActorRef Target, ActorCore.Message Message)> Sent { get; } = [];
    public List<JsonElement> Recorded { get; } = [];
    public NativeState Native => (NativeState)State;

    public Models.InstanceInfo Instance { get; }
    public const long DefaultNow = 1_700_000_000_000;
    public long Now { get; private init; } = DefaultNow;
    public IReadOnlyList<ActorCore.Message> Inbox { get; }
    public object State { get; set; }
    public object? Ambient => null;
    public object? Memory { get; set; }
    public string? JobPool { get; private init; }

    public void Emit(string channel, object? item) => Emitted.Add((channel, item as JsonNode));

    /// <summary>What the turn emitted on its live channels, such as an HTTP response.</summary>
    public List<(string Channel, JsonNode? Item)> Emitted { get; } = [];
    public void Reply(ActorCore.Message message, string channel, object? item) { }
    public string Send(ActorCore.ActorRef target, string kind, object? payload = null, long? dueAt = null)
    {
        var id = $"sent-{++_sent}";
        Sent.Add((target, new ActorCore.Message(id, kind, payload is null ? null : JsonSerializer.Serialize(payload), Instance.Ref)));
        return id;
    }
    public void Recall(string id) => Recalled.Add(id);

    /// <summary>The messages to itself that this turn took back.</summary>
    public List<string> Recalled { get; } = [];

    public ActorCore.ActorRef Start(Models.WorkflowStart spec, ActorCore.Placement placement = ActorCore.Placement.WithParent, bool detached = false)
    {
        Children.Add((spec, detached));
        return new ActorCore.ActorRef($"child-{Children.Count}");
    }

    public void StartJob(string key, object? arguments = null, TimeSpan? timeout = null, string? pool = null)
    {
        Jobs.Add((key, arguments is null ? null : JsonSerializer.Serialize(arguments, arguments.GetType())));
        JobTimeouts.Add(key, timeout);
        JobPools.Add(key, pool);
    }

    public Dictionary<string, TimeSpan?> JobTimeouts { get; } = [];
    public Dictionary<string, string?> JobPools { get; } = [];

    /// <summary>The jobs this turn started: each one's key and its arguments as the foundation stores them.</summary>
    public List<(string Key, string? Arguments)> Jobs { get; } = [];

    /// <summary>
    /// Runs the jobs this turn started with <paramref name="model"/>'s job runner, as a worker does, and delivers their results
    /// to the instance's next turn.
    /// </summary>
    public async Task<NativeTurn> FinishJobsAsync(NativeExecutionModel model)
    {
        var finished = new List<ActorCore.Message>();
        foreach (var (key, arguments) in Jobs)
        {
            var value = await model.ExecuteJobAsync(new Job(Instance.Ref, key, arguments), CancellationToken.None);
            var result = JsonSerializer.Serialize(value, value?.GetType() ?? typeof(object));
            finished.Add(new ActorCore.Message($"finished-{key}", ActorCore.Kinds.JobFinished, JsonSerializer.Serialize(new ActorCore.JobFinished(key, result, null))));
        }
        return await DeliverAsync(model, [.. finished]);
    }

    internal sealed record Job(ActorCore.ActorRef Actor, string Key, string? Arguments) : ActorCore.IJob
    {
        public string AttemptId => "attempt-1";
        public int AttemptNumber => 1;
        public int FailedAttempts => 0;
        public long? Deadline => null;
    }
    public void CancelJob(string key) { }
    public void Hold(ActorCore.Message message) { }
    public void Subscribe(string key, string wait, bool keep = false) => Subscribed.Add((key, wait));
    public void Unsubscribe(string key, string wait) => Unsubscribed.Add((key, wait));
    public string Publish(string key, string? payload, TimeSpan keepFor)
    {
        Published.Add((key, payload));
        return $"event-{++_sent}";
    }

    /// <summary>The subscriptions this turn made, the ones it removed and the events it published.</summary>
    public List<(string Key, string Wait)> Subscribed { get; } = [];
    public List<(string Key, string Wait)> Unsubscribed { get; } = [];
    public List<(string Key, string? Payload)> Published { get; } = [];
    public List<Contract.ActorValueRecord> RecordedValues { get; } = [];
    public void RecordValue(Contract.ActorValueRecord value) => RecordedValues.Add(value);
    public void Record(object entry) => Recorded.Add(JsonSerializer.SerializeToElement(entry));
    public void Rebind(string workflow) { }
    public bool TryReadInstanceName(out string? value)
    {
        value = Labels.TryGetValue(NativeLabels.InstanceName, out var updated)
            ? updated
            : PriorLabels?.GetValueOrDefault(NativeLabels.InstanceName);
        return PriorLabels is not null;
    }

    /// <summary>A label this turn refuses to set, as a real turn does past its label limit; null refuses none.</summary>
    public static readonly AsyncLocal<string?> RefusedLabel = new();

    public List<string> ScalarLabelWrites { get; } = [];

    public void SetLabel(string name, string? value)
    {
        ScalarLabelWrites.Add(name);
        CheckLabel(name);
        Labels[name] = value;
    }

    public bool TrySetCorrelationAndInstanceName(string? correlationId, string? instanceName)
    {
        if (!SupportsLabelPair) return false;
        CheckLabel(NativeLabels.CorrelationId);
        CheckLabel(NativeLabels.InstanceName);
        Labels[NativeLabels.CorrelationId] = correlationId;
        Labels[NativeLabels.InstanceName] = instanceName;
        return true;
    }

    private static void CheckLabel(string name)
    {
        if (StringComparer.Ordinal.Equals(RefusedLabel.Value, name))
            throw new ArgumentException($"Label '{name}' is over this turn's limit.");
    }

    public void RecordOutput(object output) => RecordedOutput = (JsonNode)output;

    public void SetStatus(ActorCore.ActorStatus status, string? subStatus = null, object? output = null)
    {
        Status = status;
        SubStatus = subStatus;
        Output = output as JsonNode;
    }
}
