using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model.WorkflowActors;

/// <summary>What a workflow actor's header says about its run (<see cref="WorkflowActor.DescribeRun"/>).</summary>
public sealed record WorkflowRunHeader(string Workflow, string Definition, bool Suspended, string? SubStatus, DateTimeOffset? StartedAt)
{
    /// <summary>The execution model of the committed run.</summary>
    public string? Model { get; init; }

    /// <summary>The journal history retained for the committed run.</summary>
    public History History { get; init; } = History.Full;

    /// <summary>Whether the actor was started in Ephemeral mode.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Ephemeral { get; init; }

    /// <summary>The exact publication selection and any caller attribution retained by a published start.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WorkflowPublishedStart? PublishedStart { get; init; }

    /// <summary>The exact authoring selection and Runtime authority of a scoped Test Run.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WorkflowTestStart? TestStart { get; init; }
}

/// <summary>Publication selection retained independently of the executable material selected to run.</summary>
public sealed record WorkflowPublishedStart(string SourceReferenceId, string SourceKind, string SourceId, string? SourceVersion,
    string DefinitionVersionId, string ArtifactVersion, string ActivationId, string SlotId, string SlotName, long SlotRevision,
    string SourceDigest, string? SubjectId);

/// <summary>Test scope and authoring source retained independently of the executable material selected to run.</summary>
public sealed record WorkflowTestStart(string ScopeId, DateTimeOffset ExpiresAt, string? Tenant, string Partition,
    string SourceReferenceId, string SourceKind, string SourceId, string? SourceVersion, string DefinitionVersionId,
    string ArtifactVersion, string SourceDigest, string? SubjectId)
{
    /// <summary>The isolated root proved by the child's provider-owned attached birth.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RootActor { get; init; }
}

/// <summary>Runs workflow models through the public actor contract.</summary>
public sealed partial class WorkflowActor(IEnumerable<IExecutionModel> models) : IActorType, IActorTerminalDeletionGuard, IActorContributions
{
    public const string ActorType = "workflow";

    private readonly Dictionary<string, IExecutionModel> _models = models.ToDictionary(model => model.Key, StringComparer.Ordinal);

    public string Type => ActorType;
    public IReadOnlyList<Type> ContributionTypes { get; } = [typeof(ActorValueRecord), typeof(WorkflowOutputProjection)];

    public static StartSpec Start(WorkflowStart start) => Start(start, null);

    internal static StartSpec Start(WorkflowStart start, WorkflowPublishedStart? publishedStart, WorkflowTestStart? testStart = null,
        string? retainedResponseKey = null) =>
        new(ActorType, JsonSerializer.Serialize(new WorkflowHeader(start.Model, start.Workflow, null,
            Ephemeral: start.Ephemeral, History: start.History, Definition: start.Definition == start.Workflow ? null : start.Definition,
            ExecutableSelection: start.ExecutableSelection, PublishedStart: publishedStart, TestStart: testStart,
            RetainedResponseKey: retainedResponseKey)),
            start.Input, start.Ephemeral, start.History);

    internal static (string Model, string Workflow, string Definition, string? ExecutableSelection,
        WorkflowPublishedStart? PublishedStart, WorkflowTestStart? TestStart)? DescribeStart(string type, string typeData)
    {
        if (type != ActorType || JsonSerializer.Deserialize<WorkflowHeader>(typeData) is not { } header) return null;
        return (header.Model, header.Workflow, header.Definition ?? header.Workflow, header.ExecutableSelection, header.PublishedStart, header.TestStart);
    }

    public bool Withholds(ActorHeader header)
    {
        if (header.Status != ActorStatus.Running) return false;
        var workflow = ReadHeader(header);
        return workflow.Suspended || !_models.TryGetValue(workflow.Model, out var model) || workflow.Version > model.StateVersion;
    }

    public async ValueTask TurnAsync(IActorTurn turn, CancellationToken cancellationToken)
    {
        if (turn is not IActorContributionSink contributions)
            throw new InvalidOperationException("A workflow actor requires a contribution sink for recorded values.");

        // Only the model's own turn hands memory on. A command such as suspend or migrate ends what the process kept.
        var memory = turn.Memory;
        turn.Memory = null;
        var header = turn.Header;
        var workflow = ReadHeader(header);
        if (header.Status == ActorStatus.Running && workflow.TestStart is { } test &&
            DateTimeOffset.FromUnixTimeMilliseconds(turn.Now) >= test.ExpiresAt)
        {
            turn.End(ActorStatus.Cancelled);
            return;
        }
        if (workflow.Model == MigrationPlanModel.ModelKey && turn.StartSettings is { } settings &&
            settings is not { History: History.Full, Ephemeral: false })
        {
            turn.End(ActorStatus.Faulted, "A migration plan needs a durable Full journal.");
            return;
        }
        var command = turn.Inbox.Count == 1 ? turn.Inbox[0].Kind : null;
        if (command is Kinds.Suspend or Kinds.Resume)
        {
            if (header.Status == ActorStatus.Running)
                WriteHeader(turn, workflow, workflow with { Suspended = command == Kinds.Suspend });
            return;
        }

        if (command == Kinds.Terminate)
        {
            if (turn.State is { } saved && _models.TryGetValue(workflow.Model, out var terminatingModel) &&
                workflow.Version <= terminatingModel.StateVersion && terminatingModel is IModelMetadata metadata)
            {
                var state = ReadState(terminatingModel, workflow, saved, turn.Inbox);
                metadata.TerminateMetadata(state);
                turn.State = JsonSerializer.Serialize(state, terminatingModel.StateType);
                WriteHeader(turn, workflow, workflow with { Version = terminatingModel.StateVersion });
            }
            if (header.Status == ActorStatus.Running)
            {
                RetainResponse(turn, workflow.RetainedResponseKey, null);
                turn.End(ActorStatus.Cancelled);
            }
            return;
        }

        if (command == Kinds.Migrate)
        {
            ApplyMigration(turn, workflow, turn.Inbox[0]);
            return;
        }

        var model = GetModel(workflow.Model);
        var reader = model as IModelMetadata;
        var inbox = header.Status == ActorStatus.Running ? turn.Inbox : turn.Inbox.Where(message => reader?.HandlesMetadata(message) == true).ToArray();
        if (inbox.Count == 0) return;
        if (header.Status != ActorStatus.Running && workflow.Version is { } version && version > model.StateVersion)
        {
            var unavailable = new ModelMetadataUnavailable(header.Ref.Id, workflow.Model, version, model.StateVersion);
            foreach (var query in inbox) turn.Reply(query, "response", unavailable);
            turn.Record(unavailable);
            return;
        }
        var current = ReadState(model, workflow, turn.State, inbox);
        var modelTurn = new WorkflowTurn(turn, contributions, workflow, current, inbox) { Memory = memory };
        if (header.Status == ActorStatus.Running)
            await model.TurnAsync(modelTurn, cancellationToken);
        else
            await reader!.MetadataAsync(modelTurn, header.Status, header.EndedAt, cancellationToken);

        turn.State = JsonSerializer.Serialize(modelTurn.State, model.StateType);
        turn.Memory = modelTurn.Memory;
        // The turn that creates the state is the run's start: its time is kept in the header, which reads list runs by.
        WriteHeader(turn, workflow, modelTurn.Workflow with { Version = model.StateVersion, StartedAt = modelTurn.Workflow.StartedAt ?? turn.Now },
            modelLabels: modelTurn.LabelsChanged ? modelTurn.Labels : null);
        if (header.Status == ActorStatus.Running && modelTurn.Status != ActorStatus.Running)
        {
            RetainResponse(turn, workflow.RetainedResponseKey, null);
            if (modelTurn.Status == ActorStatus.Finished && modelTurn.Output is JsonObject outputs &&
                TerminalOutputEncoding.Capture(outputs, TerminalOutputEncoding.Limit, modelTurn.RecordedOutput) is { } projection)
                contributions.Add(projection);
            if (modelTurn.ChildNoticeMetadata is { } receipt) turn.EndWithChildNotice(modelTurn.Status, modelTurn.Output, receipt);
            else turn.End(modelTurn.Status, modelTurn.Output);
        }
    }

    public ValueTask<object?> ExecuteJobAsync(IJob job, CancellationToken cancellationToken)
    {
        if (job.Arguments is not { } payload || JsonSerializer.Deserialize<WorkflowJobArguments>(payload) is not { } arguments)
            throw new InvalidOperationException("The workflow job has no model.");
        return GetModel(arguments.Model).ExecuteJobAsync(new WorkflowJob(job, arguments.Arguments), cancellationToken);
    }

    public RestorePlan RestoreWaits(ActorHeader header, string state)
    {
        var workflow = ReadHeader(header);
        var model = GetModel(workflow.Model);
        var plan = model.RestoreWaits(Instance(header, workflow), ReadState(model, workflow, state, []));
        return plan with { Jobs = plan.Jobs.Select(job => job with { Arguments = JobArguments(workflow.Model, job.Arguments) }).ToArray() };
    }

    public long TerminalGrowth(ActorHeader header, string state)
    {
        var workflow = ReadHeader(header);
        // Termination preserves the stored state while this version cannot enter the model.
        if (!_models.TryGetValue(workflow.Model, out var model) || workflow.Version > model.StateVersion) return 0;
        var restored = ReadState(model, workflow, state, []);
        var growth = model.TerminalGrowth(Instance(header, workflow), restored);
        if (workflow.Version == model.StateVersion || growth < 0 || model is not IModelMetadata) return growth;

        // The foundation counts the stored bytes. A readable older state may expand when termination writes it back.
        var encoded = JsonSerializer.SerializeToUtf8Bytes(restored, model.StateType);
        var upgradeGrowth = Math.Max(0, encoded.Length - Encoding.UTF8.GetByteCount(state));
        return growth > long.MaxValue - upgradeGrowth ? long.MaxValue : growth + upgradeGrowth;
    }

    public bool ProtectsDeletion(ActorHeader header, string state, long now)
    {
        var workflow = ReadHeader(header);
        return !_models.TryGetValue(workflow.Model, out var model) || workflow.Version > model.StateVersion ||
            model is IModelMetadata metadata && metadata.ProtectsDeletion(ReadState(model, workflow, state, []), header.EndedAt, now);
    }

    bool IActorTerminalDeletionGuard.HasExternalDeletionGuard =>
        _models.Values.Any(model => model is IModelTerminalDeletionGuard { HasExternalDeletionGuard: true });

    ValueTask<bool> IActorTerminalDeletionGuard.ProtectsTerminalDeletionAsync(ActorHeader header, string state, long now,
        CancellationToken cancellationToken)
    {
        var workflow = ReadHeader(header);
        if (!_models.TryGetValue(workflow.Model, out var model) || workflow.Version > model.StateVersion)
            return ValueTask.FromResult(true);
        if (model is IModelTerminalDeletionGuard { HasExternalDeletionGuard: true } guard)
            return guard.ProtectsTerminalDeletionAsync(header, ReadState(model, workflow, state, []), now, cancellationToken);
        return ValueTask.FromResult(ProtectsDeletion(header, state, now));
    }

    private IExecutionModel GetModel(string model) => _models.TryGetValue(model, out var found) ? found :
        throw new InvalidOperationException($"No execution model named '{model}' is registered.");

    private sealed record ModelMetadataUnavailable(string Actor, string Model, int StoredVersion, int AvailableVersion);

    private static WorkflowHeader ReadHeader(ActorHeader header) =>
        JsonSerializer.Deserialize<WorkflowHeader>(header.TypeData) ?? throw new InvalidOperationException("The workflow header is absent.");

    internal static bool IsRunningMigrationPlan(ActorView? view, ActorRef plan) =>
        IsMigrationPlan(view, plan, requireRunning: true);

    internal static bool IsMigrationPlan(ActorView? view, ActorRef plan, bool requireRunning = false) =>
        view?.Header is { } header && header.Ref == plan && TryReadWorkflow(header) is
        { Model: MigrationPlanModel.ModelKey, Workflow: MigrationPlanModel.ModelKey, Version: > 0 and <= MigrationPlanModel.PlanVersion,
          History: History.Full, Ephemeral: false } workflow &&
        (!requireRunning || header.Status == ActorStatus.Running && !workflow.Suspended);

    internal static bool CanSelectForMigration(ActorView view, string model, string workflow) =>
        view.Header.Status == ActorStatus.Running && TryReadWorkflow(view.Header) is
            { Workflow: var current, Model: var currentModel, Version: not null, Ephemeral: false } &&
        current == workflow && currentModel == model;

    private static WorkflowHeader? TryReadWorkflow(ActorHeader header)
    {
        if (header.Type != ActorType) return null;
        try { return JsonSerializer.Deserialize<WorkflowHeader>(header.TypeData); }
        catch (JsonException) { return null; }
    }

    private static object ReadState(IExecutionModel model, WorkflowHeader workflow, string? state, IReadOnlyList<Message> inbox)
    {
        if (state is null)
        {
            var start = inbox.FirstOrDefault(message => message.Kind == Kinds.Start) ??
                throw new InvalidOperationException("A workflow without state needs its start message.");
            return model.CreateState(new WorkflowStart(workflow.Model, workflow.Workflow, start.Payload, workflow.Ephemeral, workflow.History, workflow.Definition)
            {
                ExecutableSelection = workflow.ExecutableSelection
            });
        }
        if (workflow.Version is not { } version || version > model.StateVersion)
            throw new InvalidOperationException("This model cannot read the stored state version.");
        return version < model.StateVersion ? model.UpgradeState(state, version) :
            JsonSerializer.Deserialize(state, model.StateType) ?? throw new InvalidOperationException("The workflow state is absent.");
    }

    /// <summary>
    /// The header labels the actor writes itself: the definition id, which reads select instances by, the executable it runs
    /// (the workflow, an artifact on a publishing host, also in the type data), and the migration plan an
    /// instance answered, which must outlive a full type data. Any other label is a model's (<see cref="ITurn.SetLabel"/>).
    /// The state version is in the type data only.
    /// </summary>
    private static bool ActorLabel(string name) => name is DefinitionLabel or ExecutableLabel or AnsweredPlanLabel;

    internal const string DefinitionLabel = "definition";

    /// <summary>The executable label, which the Foundation also records with a root's birth.</summary>
    internal const string ExecutableLabel = "executable";

    /// <summary>The most labels a model holds: the foundation's header holds six, and the actor's own are at most three.</summary>
    /// <remarks>The actor's own three are the definition, the executable and an answered migration plan.</remarks>
    internal const int MaxModelLabels = 3;

    /// <summary>
    /// A published root start, with the labels its header carries from birth: the definition and the executable. The
    /// Foundation records the executable with the birth, so a store can tell whether a publication still has runs.
    /// </summary>
    internal static StartSpec StartPublished(WorkflowStart start, WorkflowPublishedStart publishedStart) =>
        Start(start, publishedStart) with { Labels = PublishedLabels(start) };

    /// <summary>The birth labels of a published root start: its definition and its executable.</summary>
    internal static IReadOnlyDictionary<string, string> PublishedLabels(WorkflowStart start) =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [DefinitionLabel] = start.Definition ?? start.Workflow,
            [ExecutableLabel] = start.Workflow
        };

    private static void WriteHeader(IActorTurn turn, WorkflowHeader previous, WorkflowHeader next, string? answeredPlan = null,
        IReadOnlyDictionary<string, string>? modelLabels = null)
    {
        if (previous == next && answeredPlan is null && modelLabels is null) return;
        var labels = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [DefinitionLabel] = next.Definition ?? next.Workflow,
            [ExecutableLabel] = next.Workflow
        };
        answeredPlan ??= turn.Header.Labels.GetValueOrDefault(AnsweredPlanLabel);
        if (answeredPlan is not null) labels.Add(AnsweredPlanLabel, answeredPlan);
        // A model's labels are kept across the actor's own header writes.
        foreach (var (name, value) in modelLabels ?? turn.Header.Labels.Where(p => !ActorLabel(p.Key)).ToDictionary()) labels[name] = value;
        turn.SetHeader(previous == next ? turn.Header.TypeData : JsonSerializer.Serialize(next), labels);
    }

    private static InstanceInfo Instance(ActorHeader header, WorkflowHeader workflow)
    {
        var tenant = workflow.TestStart?.Tenant ?? header.Tenant;
        var subject = workflow.TestStart is { } test ? test.SubjectId : workflow.PublishedStart?.SubjectId;
        return new(header.Ref, header.Tenant, workflow.Model, workflow.Workflow, header.Parent)
        {
            Definition = workflow.Definition,
            ExecutableSelection = workflow.ExecutableSelection,
            TestScopeId = workflow.TestStart?.ScopeId,
            Subject = string.IsNullOrEmpty(subject) ? null : new(tenant, subject)
        };
    }

    private static void RetainResponse(IActorTurn turn, string? key, object? value)
    {
        if (key is null) return;
        if (turn is not IRetainedRootResponseTurn retained)
            throw new NotSupportedException("This workflow start requires the qualified retained response provider.");
        retained.RetainFirstResponse(key, SerializeValue(value));
    }

    private static string? SerializeValue(object? value) => value is null ? null : JsonSerializer.Serialize(value, value.GetType());

    private static string JobArguments(string model, string? arguments) => JsonSerializer.Serialize(new WorkflowJobArguments(model, arguments));

    /// <param name="Workflow">The workflow the model runs; a migration rebinds it.</param>
    /// <param name="Definition">The definition it is a version of, when not itself: the <c>definition</c> label.</param>
    /// <param name="StartedAt">When the run started, in Unix milliseconds: the time of the turn that created its state.</param>
    private sealed record WorkflowHeader(string Model, string Workflow, int? Version, bool Suspended = false,
        string? SubStatus = null, bool Ephemeral = false, History History = History.Full,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Definition = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? StartedAt = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? ExecutableSelection = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        WorkflowPublishedStart? PublishedStart = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        WorkflowTestStart? TestStart = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? RetainedResponseKey = null);

    /// <summary>
    /// What a workflow actor's header says about its run, for reads that list runs: the workflow it runs (an artifact on a
    /// publishing host), the definition that is a version of, whether it is suspended, its sub-status (a fault's code), and
    /// when it started; or null when <paramref name="header"/> is not a workflow actor's.
    /// </summary>
    public static WorkflowRunHeader? DescribeRun(ActorHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);
        if (header.Type != ActorType) return null;
        WorkflowHeader? workflow;
        try { workflow = JsonSerializer.Deserialize<WorkflowHeader>(header.TypeData); }
        catch (JsonException) { return null; }
        return workflow is null ? null : new(workflow.Workflow, workflow.Definition ?? workflow.Workflow,
            workflow.Suspended, workflow.SubStatus, workflow.StartedAt is { } started ? DateTimeOffset.FromUnixTimeMilliseconds(started) : null)
            { Model = workflow.Model, History = workflow.History, Ephemeral = workflow.Ephemeral, PublishedStart = workflow.PublishedStart, TestStart = workflow.TestStart };
    }

    internal sealed record WorkflowJobArguments(string Model, string? Arguments);

    private sealed class WorkflowJob(IJob original, string? arguments) : IJob
    {
        public ActorRef Actor => original.Actor;
        public string? Tenant => original.Tenant;
        public string Key => original.Key;
        public string? Arguments => arguments;
        public string AttemptId => original.AttemptId;
        public int AttemptNumber => original.AttemptNumber;
        public int FailedAttempts => original.FailedAttempts;
        public long? Deadline => original.Deadline;
    }

    private sealed class WorkflowTurn(IActorTurn turn, IActorContributionSink contributions, WorkflowHeader workflow, object state, IReadOnlyList<Message> inbox) : ITurn
    {
        public WorkflowHeader Workflow { get; private set; } = workflow;
        public ActorStatus Status { get; private set; } = turn.Header.Status;
        public object? Output { get; private set; }

        public InstanceInfo Instance { get; } = WorkflowActor.Instance(turn.Header, workflow);
        public long Now => turn.Now;
        public IReadOnlyList<Message> Inbox => inbox;
        public object State { get; set; } = state;
        public object? Memory { get; set; }
        public object? Ambient => turn.Ambient;

        public void Emit(string channel, object? item)
        {
            if (channel == "response" && item is not null)
                RetainResponse(turn, Workflow.RetainedResponseKey, item);
            turn.Emit(channel, item);
        }
        public void Reply(Message message, string channel, object? item) => turn.Reply(message, channel, item);
        public string Send(ActorRef target, string kind, object? payload, long? dueAt) => turn.Send(target, kind, SerializeValue(payload), dueAt);
        public void Recall(string id) => turn.Recall(id);
        public ActorRef Start(WorkflowStart spec, Placement placement, bool detached)
        {
            if (Workflow.TestStart is not { } test) return turn.Start(WorkflowActor.Start(spec), placement, detached);
            if (detached) throw new InvalidOperationException("A Test Run may start only attached child workflows.");
            return turn.Start(WorkflowActor.Start(spec, null, test with { RootActor = test.RootActor ?? Instance.Ref.Id }), placement);
        }
        public void StartJob(string key, object? arguments, TimeSpan? timeout, string? pool) =>
            turn.StartJob(key, JobArguments(Instance.Model, SerializeValue(arguments)), timeout, pool);
        public void CancelJob(string key) => turn.CancelJob(key);
        public void Hold(Message message) => turn.Hold(message);
        public void Subscribe(string key, string wait, bool keep) => turn.Subscribe(key, wait, keep);
        public void Unsubscribe(string key, string wait) => turn.Unsubscribe(key, wait);
        public string Publish(string key, string? payload, TimeSpan keepFor) => turn.Publish(key, payload, keepFor);
        public void Record(object entry) => turn.Record(entry);
        public void RecordValue(ActorValueRecord value) => contributions.Add(value);
        public void Rebind(string workflow) => Workflow = Workflow with { Workflow = workflow };

        /// <summary>The model's labels, as the turn leaves them.</summary>
        public Dictionary<string, string> Labels { get; private set; } = turn.Header.Labels.Where(p => !ActorLabel(p.Key)).ToDictionary(StringComparer.Ordinal);
        public bool LabelsChanged { get; private set; }

        public bool TryReadInstanceName(out string? value)
        {
            value = Labels.GetValueOrDefault("instanceName");
            return true;
        }

        public void SetLabel(string name, string? value) => LabelsChanged |= SetLabel(Labels, name, value);

        public bool TrySetCorrelationAndInstanceName(string? correlationId, string? instanceName)
        {
            // Validate against the labels as of this turn, including any earlier successful writes.
            var labels = new Dictionary<string, string>(Labels, StringComparer.Ordinal);
            var changed = SetLabel(labels, "correlationId", correlationId);
            changed |= SetLabel(labels, "instanceName", instanceName);
            if (changed)
            {
                Labels = labels;
                LabelsChanged = true;
            }
            return true;
        }

        private static bool SetLabel(Dictionary<string, string> labels, string name, string? value)
        {
            if (string.IsNullOrEmpty(name) || ActorLabel(name))
                throw new ArgumentException($"'{name}' is no label a model may set.", nameof(name));
            if (System.Text.Encoding.UTF8.GetByteCount(name) > 1_024 || value is not null && System.Text.Encoding.UTF8.GetByteCount(value) > 1_024)
                throw new ArgumentException("A label's name and value are at most 1,024 UTF-8 bytes.", nameof(value));
            if (value is null) return labels.Remove(name);
            if (!labels.ContainsKey(name) && labels.Count >= MaxModelLabels)
                throw new ArgumentException($"A model holds at most {MaxModelLabels} labels.", nameof(name));
            if (labels.TryGetValue(name, out var current) && current == value) return false;
            labels[name] = value;
            return true;
        }

        internal string? ChildNoticeMetadata { get; private set; }

        public void SetChildNoticeMetadata(string metadata) => ChildNoticeMetadata = metadata;

        public object? RecordedOutput { get; private set; }
        public void RecordOutput(object output) => RecordedOutput = output ?? throw new ArgumentNullException(nameof(output));

        public void SetStatus(ActorStatus status, string? subStatus, object? output)
        {
            if (turn.Header.Status != ActorStatus.Running && status != turn.Header.Status)
                throw new InvalidOperationException("The status of an ended workflow is final.");
            (Status, Output) = (status, output);
            Workflow = Workflow with { SubStatus = subStatus };
        }
    }
}
