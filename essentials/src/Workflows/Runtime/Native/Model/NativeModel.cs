using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native;

public static class Modes
{
    public const string Ephemeral = "Ephemeral", Balanced = "Balanced", Durable = "Durable";
}

/// <summary>Messages the native model understands besides the kernel's own kinds (start, child-finished, job-finished, event).</summary>
public static class NativeKinds
{
    public const string Continue = "native.continue";   // a Durable boundary: the burst goes on in the next turn
    public const string Timer = "native.timer";         // a Delay is due
    public const string Resume = "native.resume";       // an outsider resumes a wait by its stimulus, without the event tables
    public const string Cancel = "native.cancel";
    public const string LocalKey = "native.local-key";
    public const string LocalEvent = "native.local-event"; // a local Publish Event: only this instance's waits hear it (spec 1259)
}

/// <summary>A local Publish Event, delivered to the publishing instance after its turn commits (spec 1259).</summary>
internal sealed record LocalEventPublished(string Event, string? CorrelationId, JsonNode? Payload);
internal sealed record LocalKeyPublished(string Key, JsonNode? Payload);

/// <summary>Deliberate defects of the model, one per check of the simulation (NATIVE.md, section 5).</summary>
[Flags]
public enum NativeFlaw
{
    None = 0,
    InFlightInMemory = 1 << 0,  // Durable: the executed work item leaves the agenda only in memory
    JoinWithoutGuard = 1 << 1,  // Parallel: no joined flag, and the join does not cancel the other branches
    ResumeAnyChild = 1 << 2,    // a child-finished resumes every child wait, not the one for that child
    NoAttemptCommit = 1 << 3,   // Durable: an External activity runs without its attempt committed first
    ScopeInMemory = 1 << 4,     // an iteration scope is kept in memory only
    // The graph engine's flaws (FlowchartFlaws), the sketch's four, for G1, G2, G3 and G5 (NATIVE.md, section 6):
    NoDeadPaths = 1 << 5,       // an untaken connection emits no dead arrival
    NoRoundReset = 1 << 6,      // a loop-closing connection opens no new round
    DeadPathRunsNode = 1 << 7,  // a node whose every inbound arrived dead is run
    CancelLeavesPaths = 1 << 8, // a first-wins race completes without cancelling its losers
    // Round 5 C, the effect key (N7): minted per turn instead of derived from committed facts, so a resend carries another
    // key; without the node, so two activities in one scope share a key; without the iteration path, so two iterations
    // of one activity do.
    UnstableEffectKey = 1 << 9,
    NodelessEffectKey = 1 << 10,
    PathlessEffectKey = 1 << 11,
    TurnLocalJoinOrdinal = 1 << 12, // a Flowchart join's firing ordinal counted per turn in memory instead of from the committed firings
    FlatRetryGeneration = 1 << 13,  // every retry successor is generation 1, so the second retry of one activation shares its key with the first
    FreshTurnSwapsLoopKeys = 1 << 14, // a turn that is not a redelivery swaps a While's first two iterations in the key, so a lost first attempt sends another activation's valid key
}

/// <summary>An HTTP start gives its trigger as the turn's ambient value instead (the kernel's Ambient: never stored).</summary>
public sealed record NativeStart(string Mode = Modes.Balanced, JsonObject? Input = null, string? TriggerNode = null, JsonNode? Trigger = null)
{
    /// <summary>The correlation id a Dispatch Workflow gave this child: its own, or its parent's.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CorrelationId { get; init; }
}

public sealed record TimerFired(string Wait);

public sealed record ResumeStimulus(string Event, JsonNode? Payload = null);

/// <summary>A background job's ticket. Its iteration path and effect key are computed in the turn that starts it and committed with it (round 5 C).</summary>
public sealed record BackgroundArgs(string Workflow, string Node, string Frame, JsonObject Inputs, string? IterationPath = null, string? EffectKey = null)
{
    /// <summary>The exact executable remembered when this job was issued, when the run selected one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExecutableSelection { get; init; }

    /// <summary>The frame's committed attempt (a durable external node commits 1 before it runs); 0 when none was committed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Attempt { get; init; }
}

public sealed record BackgroundResult(TransitionKind Kind, JsonNode? Result, string Outcome, ActivityFault? Fault, IReadOnlyList<string>? Outcomes = null);

public class NativeExecutionOptions
{
    public NativeFlaw Flaws { get; init; }
    public int MaxActivitiesPerTurn { get; init; } = 1000;

    /// <summary>The outstanding job limit enforced by the hosting foundation for each run.</summary>
    internal int MaxOutstandingJobs { get; init; } = int.MaxValue;

    internal bool AssignmentBackedJobAdmission { get; init; }

    /// <summary>Uses versioned structural journal records for an opted-in host.</summary>
    public bool UseStructuralJournal { get; init; }

    /// <summary>The host's positive approval and bounds for assignment history.</summary>
    public NativeAssignmentCapturePolicy? AssignmentCapture { get; init; }

    /// <summary>Lets a host deliver an explicitly selected Event start with no payload.</summary>
    public bool AuthoredEventStarts { get; init; }


    /// <summary>
    /// Whether the host's foundation takes the model's self-sends. With them, a Balanced or Ephemeral burst that reaches
    /// <see cref="MaxActivitiesPerTurn"/> continues in the next turn. Without them a burst runs on to its next wait or end in
    /// one turn, bounded by the state and history size limits and by <see cref="MaxActivitiesPerBurst"/>, past which the
    /// workflow faults (<c>native.burst.limit</c>).
    /// </summary>
    public bool SelfSends { get; init; } = true;

    /// <summary>
    /// The most activities one turn runs without waiting on a host without self-sends (<see cref="SelfSends"/>): the bound a
    /// burst is held to, the same however loaded the host is.
    /// </summary>
    public int MaxActivitiesPerBurst { get; init; } = 10_000;

    /// <summary>
    /// A backstop on a host without self-sends (<see cref="SelfSends"/>): the longest one turn runs without waiting before
    /// the workflow faults (<c>native.burst.limit</c>). It keeps a turn from holding its node; it is not a correctness bound,
    /// and how much work fits in it depends on the host's load.
    /// </summary>
    public TimeSpan MaxBurstDuration { get; init; } = TimeSpan.FromSeconds(30);
    public AdmissionFlaw AdmissionFlaws { get; init; }
    public TimeSpan EventWindow { get; init; } = TimeSpan.FromHours(1);
    internal object? PrototypeBackgroundServices { get; set; }
    /// <summary>The console stream for WriteLine and WriteLines in this model.</summary>
    public TextWriter? ConsoleOutput { get; init; }
    /// <summary>The host's script engine for RunJavaScript; without it a script faults.</summary>
    public INativeScripts? Scripts { get; init; }
    /// <summary>The host's evaluator for host expressions (JavaScript, Liquid); without it such a binding faults its activation.</summary>
    public INativeExpressions? Expressions { get; init; }
    /// <summary>The host's storage drivers; a workflow that names one does not run without it.</summary>
    public INativeValueStorage? ValueStorage { get; init; }
    // The host guarantees that its input bindings may repeat as a whole before a successful snapshot.
    internal bool RepeatableRegisteredInputs { get; init; }
    internal Func<NativeHostedCall, CancellationToken, ValueTask<Transition>>? RunRegisteredLeaf { get; init; }
    internal bool DetachedRegisteredWork { get; init; }
    internal Func<string, Contract.ActorRef, IReadOnlyDictionary<string, string>, CancellationToken,
        ValueTask<IReadOnlySet<string>>>? ReadAcknowledgedRegisteredWaits { get; init; }
    internal Func<Contract.IJob, RegisteredWorkRequest, CancellationToken, ValueTask<JsonElement?>>? RunRegisteredWork { get; init; }
    /// <summary>Reads a background activity's timeout input by the activities' own rule; null for a value that rule refuses.</summary>
    internal Func<JsonNode, TimeSpan?>? ReadBackgroundTimeout { get; set; }
    /// <summary>The host's runner for the composites it installs (<see cref="HostedComposite"/>, spec 1265); null where it runs none.</summary>
    public INativeHostedComposites? HostedComposites { get; init; }

    /// <summary>Validates a present value against an authored reusable activity output's pinned type.</summary>
    public Func<GraphOutputAssignment, JsonNode, bool>? ValidateGraphOutput { get; init; }

    /// <summary>
    /// What a publishing host serves for the id a Dispatch Workflow names. A designer's Dispatch names a definition, and a
    /// publishing host serves each definition as one artifact at a time, so it answers with the workflow id it serves now,
    /// with none, or with several (<see cref="ServedDefinition"/>). It is read once per child start, and that one answer
    /// decides the start:
    /// <list type="bullet">
    /// <item>one workflow: the child starts it;</item>
    /// <item>several, none of them the default: the Dispatch faults with <c>dispatch.ambiguous</c>;</item>
    /// <item>none: the child starts the workflow the id names if the registry holds it, and otherwise the Dispatch faults
    /// with <c>dispatch.unpublished</c>. A child start never goes through <see cref="ResolveWorkflow"/>.</item>
    /// </list>
    /// Without it, the child starts the workflow the id names. It is read inside the turn, so a turn that runs again after a
    /// lost commit may start a version published in between.
    /// </summary>
    public Func<string, ServedDefinition>? ServedWorkflow { get; init; }

    /// <summary>Validates and normalizes the evaluated inputs of an exact compiled child, and resolves its mode, before staging its start.</summary>
    internal Func<TestRunChildSelection, JsonObject?, CancellationToken, ValueTask<(JsonObject? Inputs, string? Mode, ActivityFault? Refusal)>>?
        PrepareTestRunChildStart { get; init; }
    internal Func<TestRunChildSelection, JsonObject?, CancellationToken, ValueTask<(JsonObject? Inputs, string? Mode, ActivityFault? Refusal)>>?
        PreparePublishedChildStart { get; init; }

    /// <summary>
    /// The workflow for an id the registry does not hold, which the host loads (null when it has none). A publishing host's
    /// registry holds, after a restart, the versions its slots serve, and an instance started on an earlier version still runs
    /// that version: the host loads it from its artifacts. Also consulted when a cached workflow differs from a turn or
    /// job's exact selection. A matching result joins the registry. A migration's check reads the registry only, and a
    /// Dispatch never starts a child through it (<see cref="ServedWorkflow"/>).
    /// </summary>
    public Func<string, CancellationToken, ValueTask<Workflow?>>? ResolveWorkflow { get; init; }
}

/// <summary>What a publishing host serves for a definition (<see cref="NativeExecutionOptions.ServedWorkflow"/>): one workflow, none, or several.</summary>
public readonly record struct ServedDefinition
{
    private ServedDefinition(string? workflow, bool several, Workflow? selected = null) =>
        (Workflow, Several, Selected) = (workflow, several, selected);

    /// <summary>The workflow that serves the definition, when one does.</summary>
    public string? Workflow { get; }

    internal Workflow? Selected { get; }

    /// <summary>Whether several serve it and none is the one a Dispatch reaches first.</summary>
    public bool Several { get; }

    public static ServedDefinition None => default;
    public static ServedDefinition SeveralServe => new(null, true);
    public static ServedDefinition By(string workflow) => new(workflow ?? throw new ArgumentNullException(nameof(workflow)), false);

    /// <summary>Captures the served workflow and its exact executable selection in one read.</summary>
    public static ServedDefinition FromWorkflow(Workflow workflow) =>
        new((workflow ?? throw new ArgumentNullException(nameof(workflow))).Id, false, workflow);

    // Selection evidence travels with the answer. The public serving decision is still its workflow ID and ambiguity.
    public bool Equals(ServedDefinition other) => Workflow == other.Workflow && Several == other.Several;
    public override int GetHashCode() => HashCode.Combine(Workflow, Several);
}

// ---- the state: live frames, scheduled work, waits, variables, results ---------------------------------------------

public sealed partial class NativeState
{
    public string Mode { get; set; } = Modes.Balanced;
    public bool Started { get; set; }
    public long Next { get; set; }
    public Dictionary<string, Frame> Frames { get; set; } = new(StringComparer.Ordinal);
    public List<Work> Agenda { get; set; } = [];
    public Dictionary<string, WaitEntry> Waits { get; set; } = new(StringComparer.Ordinal);
    // A canceled wait can still occupy a root-provider job slot until its result or deadline settles.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal HashSet<string>? RetiredJobSlots { get; set; }

    public Dictionary<string, JsonNode?> Variables { get; set; } = new(StringComparer.Ordinal);
    /// <summary>The correlation id Set Correlation Id set, which an expression's instance parameter reads; the label holds it too.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CorrelationId { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? InstanceName { get; set; }
    public Dictionary<string, JsonNode?> Results { get; set; } = new(StringComparer.Ordinal);
    public string? TriggerNode { get; set; }
    public JsonNode? Trigger { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool EmptyEventStartPending { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, InvocationInbox>? Inboxes { get; set; }
}

/// <summary>Owned activity state: running/waiting, or a retained fault awaiting intervention.</summary>
public sealed partial class Frame
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal JsonObject? RegisteredWaitInputs { get; set; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? RegisteredWaitIterationPath { get; set; }

    public string Id { get; set; } = "";
    public string Node { get; set; } = "";
    public string? Parent { get; set; }
    public string? Tag { get; set; }
    public JsonNode? State { get; set; }
    public Dictionary<string, JsonNode?>? Scope { get; set; }
    public int Attempt { get; set; }
    [JsonIgnore]
    internal NativeWorkflowStateChanges CommittedWorkflowState { get; set; }
    [JsonIgnore] internal Dictionary<string, JsonNode?>? LiveScope;   // only under NativeFlaw.ScopeInMemory
}

/// <summary>Scheduled work: execute a node as a new frame, or resume a frame's wait.</summary>
public sealed partial class Work
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal bool SelectiveRetry { get; set; }

    public bool Resume { get; set; }
    public string Frame { get; set; } = "";
    public string? Node { get; set; }
    public string? Parent { get; set; }
    public string? Tag { get; set; }
    public Dictionary<string, JsonNode?>? Scope { get; set; }
    public string? Wait { get; set; }
    public JsonNode? Payload { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? EventDeliveryId { get; set; }
    public int Attempt { get; set; }       // External in Durable: the attempt committed before it runs
    [JsonIgnore] internal Dictionary<string, JsonNode?>? LiveScope;
    [JsonIgnore] internal bool Gone;       // only under NativeFlaw.InFlightInMemory
}

public sealed record WaitEntry(string Frame, string Kind, string Key, long Creation = 0)
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal bool AllowsTestDelivery { get; init; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal bool TracksResumption { get; init; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? PublicWaitId { get; init; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? OpeningWaitPrefix { get; init; }

    /// <summary>An Event wait's second subscription, the key of its correlation id (spec 1259); null without one.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CorrelationKey { get; init; }

    /// <summary>An Event wait's match deadline in Unix ms (spec 1259): an event at or after it does not resume the wait.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? Expires { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? Due { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Contract.JobSpec? Job { get; init; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal RegisteredWorkRequest? PendingRegisteredWork { get; init; }


}

// ---- the model -----------------------------------------------------------------------------------------------------

/// <summary>One turn: take the inbox, then run the scheduled work until everything waits, ends or meets a boundary.</summary>
internal sealed partial class Burst(WorkflowRegistry registry, NativeExecutionOptions options, INativeTurn turn, CancellationToken cancellationToken,
    Contract.ActorStatus? ended = null, Workflow? executable = null)
{
    internal bool HasExactIdentity => turn.HasExactIdentity;
    private readonly NativeState _s = turn.State;
    private Workflow _wf => executable ?? registry.Get(turn.Workflow); // metadata-only turns never resolve authored definitions
    private Contract.ActorStatus _status = Contract.ActorStatus.Running;
    private int _executed;
    private long? _burstStart;

    internal static bool HandlesMetadata(string kind) => kind is InvocationInput.Kind or ReceiptQuery.Kind;

    private bool Has(NativeFlaw flaw) => (options.Flaws & flaw) != 0;
    internal bool Flawed(NativeFlaw flaw) => Has(flaw);
    private bool Durable => _s.Mode == Modes.Durable;
    private string NewId(string prefix) => prefix + ++_s.Next;

    public async ValueTask RunAsync()
    {
        try
        {
            await RunTurnAsync();
            await DeliverCancellationNoticesAsync();
            PruneVariableVersions();
            await KeepStoredValuesAsync();
        }
        catch
        {
            // The turn's own failure is the one to report, not a session that also fails to close.
            try { await CloseExpressionsAsync(); }
            catch (Exception) { /* the turn already failed */ }
            throw;
        }
        await CloseExpressionsAsync();
    }

    private async ValueTask RunTurnAsync()
    {
        LexicalScopes.Validate(_s);
        NativeInterventions.Validate(_s);
        if (AdmitPrefix()) return;
        // A saved instance its workflow can no longer run ends faulted before anything runs (SavedStateMismatch). The turn's
        // other messages still get their answers: metadata is held as always, a retry is answered (nothing is left to
        // retry), and the rest find the run ended.
        var mismatchEnded = false;
        if (_s.Started && SavedStateMismatch() is { } mismatched)
        {
            _incompatibleCheckpoint = true;
            mismatchEnded = EndOnSavedStateMismatch(mismatched);
        }
        else await RestoreStoredValuesAsync();
        foreach (var message in turn.Items)
            if (HandlesMetadata(message.Kind)) turn.Hold(message);
            else if (!mismatchEnded) Accept(message);
            else if (message.Kind == NativeRetry.Kind) Accept(message);
        if (mismatchEnded)
        {
            if (turn.Items.Any(message => HandlesMetadata(message.Kind))) turn.SendToSelf(NativeKinds.Continue);
            return;
        }
        FaultNotStartedOver();
        if (_retryAccepted) ContinueBurst();
        else { await DrainAsync(); if (!_checkpointRequested) DrainInputs(); }
        if (_checkpointRequested) ContinueBurst();
        FinishSignals();
        if (turn.Items.Any(message => HandlesMetadata(message.Kind))) turn.SendToSelf(NativeKinds.Continue);
    }

    // ---- messages in -------------------------------------------------------------------------------------------------

    private static T Read<T>(Contract.Message message) => System.Text.Json.JsonSerializer.Deserialize<T>(message.Payload!)!;

    private void Accept(Contract.Message m)
    {
        switch (m.Kind)
        {
            case NativeTestRunWaitControl.Deliver:
                AcceptTestRunWait(m);
                break;
            case NativeRetry.Kind:
                AcceptRetry(m);
                break;
            case Contract.Kinds.Start when !_s.Started:
            {
                _s.Started = true;
                if (turn.IsAttachedChild) _s.ChildIncidents = new ChildTerminalReceipt();
                InitializeIntervention();
                var start = System.Text.Json.JsonSerializer.Deserialize<NativeStart>(m.Payload ?? "{}")!;
                foreach (var (name, value) in _wf.Variables) _s.Variables[name] = value?.DeepClone();
                if (start.Input is { } input) _s.Variables["input"] = input.DeepClone();
                (_s.TriggerNode, _s.Trigger) = (start.TriggerNode, start.Trigger ?? turn.Ambient as JsonNode);
                if (start.CorrelationId is { } correlation)
                {
                    // The dispatching parent checked the length. A turn that holds no labels still lets expressions read the id.
                    _s.CorrelationId = correlation;
                    try { turn.SetLabel(NativeLabels.CorrelationId, correlation); }
                    catch (NotSupportedException) { }
                }
                // The caller selected the start node even when the stimulus is JSON null.
                _s.EmptyEventStartPending = _s.Trigger is null && start.TriggerNode is { } selected &&
                    (_wf.Nodes.GetValueOrDefault(selected)?.Hosted is { Waiting: true } ||
                     options.AuthoredEventStarts && NativeStartTriggers.DeliversLegacyEmptyStart(_wf, selected));
                _s.Agenda.Add(new Work { Frame = NewId("f"), Node = _wf.Root.Id });
                break;
            }
            case CompositeSignal.Kind:
                AcceptSignal(m);
                break;
            case NativeKinds.Timer:
            {
                // The timer's message is consumed by this turn. Its resume may wait in the agenda past a Durable boundary,
                // and a cancel meanwhile must not recall a message that is gone: Recall is for one not yet received.
                if (turn.TimerWait(m) is { } wait && _s.Waits.TryGetValue(wait, out var timer) && timer.Kind == "timer")
                {
                    _s.Waits[wait] = timer with { Key = "" };
                    Resume(wait, null);
                }
                break;
            }
            case Contract.Kinds.Event:
                // Friction F-N3, fixed in the merge: the kernel says which wait a delivery is for. Its key already carries
                // the correlation rule (spec 1259); a wait past its match deadline stays as it is.
                if (turn.EventWait(m) is { } eventWait && !Expired(eventWait))
                    Resume(eventWait, Values.Parse(m.Payload), m.Event?.Id);
                break;
            case NativeKinds.LocalEvent:
            {
                var old = Read<LocalEventPublished>(m);
                var key = old.CorrelationId is { } correlation ? EventCorrelation.Key(old.Event, correlation) : EventCorrelation.Key(old.Event);
                ReceiveLocalKey(new(key, old.Payload));
                break;
            }
            case NativeKinds.LocalKey:
                ReceiveLocalKey(Read<LocalKeyPublished>(m));
                break;
            case NativeKinds.Resume:
            {
                var stimulus = Read<ResumeStimulus>(m);
                if (_s.Waits.FirstOrDefault(w => w.Value.Key == EventCorrelation.Key(stimulus.Event) && !Expired(w.Value)).Key is { } wait)
                    Resume(wait, stimulus.Payload);
                break;
            }
            case Contract.Kinds.ChildFinished:
            {
                var finished = turn.ChildFinished(m);
                if (!finished.Final) break;
                var payload = new JsonObject { ["Status"] = finished.Status.ToString(), ["Output"] = finished.Output is null ? null : JsonNode.Parse(finished.Output), ["Child"] = finished.Child.Id };
                if (finished.Status == Contract.ActorStatus.Faulted && ChildTerminalReceipt.Read(finished.NoticeMetadata) is { } receipt)
                    payload["Terminal"] = JsonSerializer.SerializeToNode(receipt);
                foreach (var (id, wait) in _s.Waits.Where(w => w.Value.Kind == "child" && (w.Value.Key == finished.Child.Id || Has(NativeFlaw.ResumeAnyChild))).ToList())
                    Resume(id, payload.DeepClone());
                break;
            }
            case Contract.Kinds.JobFinished:
            {
                var finished = Read<Contract.JobFinished>(m);
                if (options.MaxOutstandingJobs != int.MaxValue) _releasedJobSlots.Add(finished.Key);
                var retired = _s.RetiredJobSlots?.Remove(finished.Key) == true;
                if (_s.RetiredJobSlots is { Count: 0 }) _s.RetiredJobSlots = null;
                if (!retired && !HandleRegisteredWork(finished))
                    Resume(finished.Key, Values.From(finished));
                break;
            }
            case NativeKinds.Cancel:
                CancelWorkflow();
                break;
        }
    }

    private bool Expired(string wait) => _s.Waits.TryGetValue(wait, out var entry) && Expired(entry);

    private bool Expired(WaitEntry wait) => wait.Expires is { } expires && turn.Now >= expires;

    private void ReceiveLocalKey(LocalKeyPublished published)
    {
        foreach (var (id, wait) in _s.Waits)
            if (wait.Kind == "event" && (wait.Key == published.Key || wait.CorrelationKey == published.Key) && !Expired(wait))
                Resume(id, published.Payload?.DeepClone());
    }

    // A wait is removed when its resume is processed, so a second delivery for it (two events, a stale timer) does nothing.
    private void Resume(string wait, JsonNode? payload, string? eventId = null)
    {
        if (_s.Waits.TryGetValue(wait, out var entry))
            _s.Agenda.Add(new Work { Resume = true, Frame = entry.Frame, Wait = wait, Payload = payload, EventDeliveryId = eventId });
    }

    // ---- the burst ---------------------------------------------------------------------------------------------------

    // These keys are either already settled or started in this turn, where cancellation retracts issuance.
    private readonly HashSet<string> _releasedJobSlots = new(StringComparer.Ordinal);

    private bool HasJobSlot() => options.AssignmentBackedJobAdmission || options.MaxOutstandingJobs == int.MaxValue ||
        (_s.RetiredJobSlots?.Count ?? 0) +
        _s.Waits.Values.Count(wait => wait.PendingRegisteredWork is null &&
            (wait.Job is not null || wait.Kind is "job" or RegisteredWork.Kind)) < options.MaxOutstandingJobs;

    private async ValueTask DrainAsync()
    {
        _s.Agenda.RemoveAll(w => w.Gone);      // only under NativeFlaw.InFlightInMemory: memory forgets now what the row still has
        while (!_checkpointRequested && _status == Contract.ActorStatus.Running)
        {
            // Resume deliveries can remove waits, including a staged invocation's competing timer or event.
            // A staged invocation takes the next physical slot ahead of fresh agenda work.
            var hasJobSlot = HasJobSlot();
            var staged = hasJobSlot ? NextStagedRegisteredWork() : null;
            if (staged is null && !_s.Agenda.Exists(w => !w.Gone)) break;
            // Durable: a boundary after every activity. Balanced and Ephemeral: one turn until all waits or ends (capped).
            if ((Durable && _executed > 0) || options.SelfSends && _executed >= options.MaxActivitiesPerTurn)
            {
                ContinueBurst();
                return;
            }
            if (!options.SelfSends && BurstLimit() is { } limit)
            {
                End(Contract.ActorStatus.Faulted, BurstLimitFaultCode, Values.From(limit));
                return;
            }
            var work = _s.Agenda.FirstOrDefault(w => !w.Gone && Runnable(w) &&
                (w.Resume || (staged is null && (hasJobSlot || !_wf.Nodes[w.Node!].Background))));
            if (work is null && staged is { } pending)
            {
                IssueStagedRegisteredWork(pending.Key, pending.Value);
                _executed++;
                continue;
            }
            if (work is null) break;
            if (!work.Resume && Durable && _wf.Nodes[work.Node!].External && work.Attempt == 0 && !Has(NativeFlaw.NoAttemptCommit))
            {
                // Not replay-safe: commit the attempt first, run it in the next turn. After a crash the row says it may have run.
                work.Attempt = 1;
                turn.RecordFrameScheduled(work.Frame, work.Attempt);
                ContinueBurst();
                return;
            }
            if (Has(NativeFlaw.InFlightInMemory) && Durable) work.Gone = true;     // MUTATION: dequeued in memory only; the commit still carries it
            else _s.Agenda.Remove(work);
            _executed++;
            try
            {
                if (work.Resume) await ResumeAsync(work);
                else await ExecuteAsync(work);
            }
            catch (NativeExpressionException failed) when (FrameOf(work) is { } frame)
            {
                Fail(frame, ExpressionFault(frame, failed));
            }
        }
        EndOnPendingFault();
    }

    internal const string BurstLimitFaultCode = "native.burst.limit";

    // A host without self-sends runs a burst in one turn. Its bound is the activity count; the time backstop keeps a turn
    // from holding its node. Past either the workflow faults with the reason, so the turn ends instead of the node stalling.
    private ActivityFault? BurstLimit()
    {
        _burstStart ??= System.Diagnostics.Stopwatch.GetTimestamp();
        if (_executed >= options.MaxActivitiesPerBurst)
            return new ActivityFault(BurstLimitFaultCode,
                $"This turn ran {_executed:N0} activities without waiting, the most this host runs in one turn. " +
                "Make the workflow wait (for an event or an HTTP request) sooner, or do less work between its waits.");
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(_burstStart.Value);
        return elapsed < options.MaxBurstDuration ? null : new ActivityFault(BurstLimitFaultCode,
            $"This turn ran {elapsed.TotalSeconds:0.#} seconds without waiting, the longest this host lets one turn hold its node " +
            $"({options.MaxBurstDuration.TotalSeconds:0.#} seconds). Make the workflow wait sooner, or do less work between its waits.");
    }

    // The frame a work item runs, for a host expression's fault: a resume's waiting frame, or the frame it starts.
    private Frame? FrameOf(Work work) => work.Resume
        ? _s.Waits.TryGetValue(work.Wait!, out var wait) ? _s.Frames.GetValueOrDefault(wait.Frame) : null
        : _s.Frames.GetValueOrDefault(work.Frame) ?? (work.Parent is null || _s.Frames.ContainsKey(work.Parent)
            ? new Frame { Id = work.Frame, Node = work.Node!, Parent = work.Parent, Tag = work.Tag, Scope = work.Scope, Attempt = work.Attempt, LiveScope = work.LiveScope, LexicalScope = work.LexicalScope }
            : null);

    private async ValueTask ExecuteAsync(Work work)
    {
        if (work.Parent is not null && !_s.Frames.ContainsKey(work.Parent)) return;     // its parent was cancelled meanwhile
        var node = _wf.Nodes[work.Node!];     // a saved work item's node exists (SavedStateMismatch); a new one's always does
        var frame = new Frame { Id = work.Frame, Node = node.Id, Parent = work.Parent, Tag = work.Tag, Scope = work.Scope, Attempt = work.Attempt, LiveScope = work.LiveScope, LexicalScope = work.LexicalScope,
            ActivityType = TypeKey(node), SelectiveRetry = work.SelectiveRetry, RetrySource = work.RetrySource, OperationKey = work.OperationKey };
        if (node.PreExecutionRefusal is { } refused)
        {
            Fail(frame, refused);
            return;
        }
        // The frame starts once its inputs are admitted: an input that does not evaluate or is refused (VF-ACT-004) faults a
        // step that never started, as spec 1232 FR-003 has it (#6794). The journal then reads its fault with no start.
        Frame? retrySource = null;
        if (work.RetrySource is not null)
        {
            var source = _s.Retries!.Values.Single(r => r.Source.Id == work.RetrySource && r.Successor == work.Frame).Source;
            retrySource = source;
            frame.RecoveryStateful = source.RecoveryStateful;
            // A retry keeps the input snapshot and the read set it was built on (spec 1221 FR-014, #6796).
            // A frame's own variables are keyed by its id, so those entries move to the successor's.
            if (work.RecoveryInputs is not null || source.InputEvaluation?.Composite is not null)
            {
                frame.VariableReads = source.VariableReads?.ToDictionary(read => Rekeyed(read.Key, source.Id, frame.Id), read => read.Value, StringComparer.Ordinal);
                frame.VariableReadValues = source.VariableReadValues?.ToDictionary(read => Rekeyed(read.Key, source.Id, frame.Id), read => read.Value?.DeepClone(), StringComparer.Ordinal);
            }
            frame.RecoveryInputs = (JsonObject?)work.RecoveryInputs?.DeepClone();
            frame.InputEvaluation = source.InputEvaluation;
            frame.RecoveryMaterial = (JsonObject)work.RecoveryMaterial!.DeepClone();
            if (!JsonNode.DeepEquals(frame.RecoveryMaterial, NativeRecoveryMaterial.Describe(_wf)))
            {
                EndOnChangedMaterial("Scheduled retry", frame);
                return;
            }
            if (!InterventionBoundary(frame, retryAlreadyPrepared: true)) throw new InvalidOperationException("Scheduled retry boundary is unsupported.");
            if (frame.InputEvaluation is { Completed: false } && !CanRetryInputEvaluation(frame, node))
                throw new InvalidOperationException("Scheduled input evaluation boundary is unsupported.");
        }
        var scope = new FrameScope(this, frame);
        JsonObject? pinned;
        try { pinned = frame.RecoveryInputs is { } savedInputs ? (JsonObject)savedInputs.DeepClone() : PinRecoveryInputs(frame, node, scope); }
        catch (NativeExpressionException failed) when (frame.InputEvaluation is { Completed: false })
        {
            // The frame has not started yet. Keep the actual scheduling identity and its failed pass's reads.
            Fail(frame, ExpressionFault(frame, failed));
            return;
        }
        if (pinned is null && frame.InputEvaluation is { Completed: false, Composite: null })
            throw new InvalidOperationException("Scheduled input evaluation could not materialize inputs.");
        if (node.Background)
        {
            // The slow activity is a background job: its intent rides in this commit, its result comes back as a message.
            var jobInputs = pinned ??
                Hydrator.Snapshot(node, b => Evaluate(b, scope), _wf.DefaultOnNull, target => Warn(frame, NullDefaulted(target)));
            _s.Frames[frame.Id] = frame;
            var wait = NewId("w");
            var path = IterationPath(frame);
            var arguments = new BackgroundArgs(_wf.Id, node.Id, frame.Id, jobInputs, path, EffectKeyOf(frame, path))
            {
                ExecutableSelection = executable?.ExecutableSelection,
                Attempt = frame.Attempt
            };
            turn.RecordFrameStart(frame);
            var jobTimeout = node.JobTimeout ?? TimeoutInput(node, arguments.Inputs);
            _s.Waits[wait] = new WaitEntry(frame.Id, "job", wait)
            {
                Job = turn.SavesWaitRecipes ? new Contract.JobSpec(wait, System.Text.Json.JsonSerializer.Serialize(arguments))
                {
                    Deadline = jobTimeout is { } timeout ? checked(turn.Now + (long)timeout.TotalMilliseconds) : null
                } : null
            };
            turn.StartJob(wait, arguments, jobTimeout);
            if (options.MaxOutstandingJobs != int.MaxValue) _releasedJobSlots.Add(wait);
            return;
        }
        if (node.Type == typeof(RegisteredLeaf))
        {
            var inputs = pinned ?? Hydrator.Snapshot(node, b => Evaluate(b, scope));
            turn.RecordFrameStart(frame);
            RecordExternalAttempt(node, frame);
            var context = Context(frame);
            RegisteredWaitCallback? waitCallback = null;
            if (node.Hosted!.Waiting)
            {
                var delivered = PendingTrigger == node.Id;
                waitCallback = new(null, delivered ? _s.Trigger : null, IsTriggerDelivery: delivered);
                if (delivered) (_s.TriggerNode, _s.Trigger, _s.EmptyEventStartPending) = (null, null, false);
            }
            var transition = await InvokeAuthored(frame, () => RegisteredLeaf.ExecuteAsync(node.Hosted, inputs, context, waitCallback));
            if (waitCallback is not null && transition.Kind == TransitionKind.Suspend)
            {
                frame.RegisteredWaitIterationPath = context.IterationPath;
                if (frame.RecoveryInputs is null) frame.RegisteredWaitInputs = (JsonObject)inputs.DeepClone();
            }
            await ApplyAsync(frame, transition);
            return;
        }
        var activity = CreateActivity(frame, node, pinned, scope);
        if (activity is null) return;
        if (activity is not CompositeActivity) turn.RecordFrameStart(frame);
        switch (activity)
        {
            case IIntrinsic set:
                if (!Admits(frame, set.Name, set.Value, out var written) || RefusesLostUpdate(frame, [set.Name])) return;
                Assign(frame, set.Name, written);
                Complete(frame, "Done", null);
                break;
            case var other when Intrinsic(frame, other):
                break;
            case CompositeActivity composite:
                _s.Frames[frame.Id] = frame;
                // A composite reads its inputs itself, some only later or never. Its start is recorded at its first act, so one
                // whose input does not evaluate before that is refused without having started, as any other node is.
                _starting = frame;
                try
                {
                    var context = new CompositeContext(this, frame, node);
                    if (frame.InputEvaluation?.Composite?.CompletedChild is { } child)
                    {
                        frame.State = retrySource!.State?.DeepClone();
                        composite.OnChildCompleted(context, child);
                    }
                    else composite.Execute(context);
                    RecordStarting();
                }
                finally { _starting = null; }
                break;
            case IStateful stateful:
            {
                var delivery = PendingTrigger == node.Id;
                var trigger = delivery ? _s.Trigger : null;
                if (delivery) (_s.TriggerNode, _s.Trigger, _s.EmptyEventStartPending) = (null, null, false);
                var context = Context(frame);
                await ApplyAsync(frame, await InvokeAuthored(frame, () => stateful.StartAsync(context, delivery, trigger)));
                break;
            }
            case ILeaf leaf:
                RecordExternalAttempt(node, frame);
                var leafContext = Context(frame);
                await ApplyAsync(frame, await InvokeAuthored(frame, () => leaf.ExecuteAsync(leafContext)));
                break;
        }
    }

    /// <summary>The composite whose first callback runs and whose start is not recorded yet.</summary>
    private Frame? _starting;

    private void RecordStarting()
    {
        if (_starting is not { } frame) return;
        _starting = null;
        turn.RecordFrameStart(frame);
    }

    private void RecordExternalAttempt(Node node, Frame frame)
    {
        if (!node.External) return;
        // The observed delivery history can flag a possible earlier turn; a false hint does not rule out a race.
        var again = turn.MayHaveRun();
        if (again && Durable) turn.Record($"m:{frame.Id}:{frame.Attempt}");
        turn.ExternalAttempt(frame.Id, node.Id, frame.Attempt, again);
    }

    internal const string MaterialChangedFaultCode = "native.recovery-material-changed";

    /// <summary>
    /// Ends the instance faulted, in this turn, when the material a step was saved with no longer matches the workflow. The
    /// step cannot run again, so the run ends rather than fail every delivery.
    /// </summary>
    private void EndOnChangedMaterial(string kind, Frame frame)
    {
        var fault = new ActivityFault(MaterialChangedFaultCode, kind + " material is unavailable." + MaterialChanged);
        // The step that met the changed material is journaled faulted with the run's fault; every other frame is cancelled.
        CloseInbox(frame.Id, "faulted");
        foreach (var (id, wait) in _s.Waits.Where(w => w.Value.Frame == frame.Id).ToList())
        {
            _s.Waits.Remove(id);
            Unregister(id, wait, cancel: true);
        }
        _s.Frames.Remove(frame.Id);
        CancelChildren(frame.Id);
        DisposeLexicalScopes(frame.Id);
        turn.RecordFrameOutcome(NativeJournalKind.Faulted, frame);
        End(Contract.ActorStatus.Faulted, fault.Code, Values.From(fault));
    }

    /// <summary>
    /// The first frame of a started instance that the current workflow can no longer run, checked once when a turn begins
    /// so that no later lookup throws or reads state saved for something else: its node is gone; its node now has another
    /// parent than its parent frame's node; it started as another activity type (<see cref="Frame.ActivityType"/>); it
    /// waits on a job and its node no longer runs as a background job, or on anything else and its node no longer resumes
    /// (a leaf, or a background job); it has children or scheduled work and its node is no longer a composite. Frames are
    /// checked in creation order. Then scheduled work: one whose node is gone, or now sits under another parent, is
    /// journaled as its own frame, which never started. Recovery material is checked where it is used. The lookups are
    /// built once, so a wide instance pays in proportion to its size on every turn.
    /// </summary>
    private Frame? SavedStateMismatch()
    {
        var waits = _s.Waits.Values.ToLookup(w => w.Frame, StringComparer.Ordinal);
        var withChildren = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in _s.Frames.Values) if (f.Parent is { } up) withChildren.Add(up);
        foreach (var w in _s.Agenda) if (!w.Resume && w.Parent is { } up) withChildren.Add(up);
        bool MovedUnder(string node, string? parentFrame) =>
            parentFrame is not null && _s.Frames.TryGetValue(parentFrame, out var parent) && _wf.Parents.GetValueOrDefault(node)?.Id != parent.Node;

        // In creation order: frame ids are a prefix and a growing number.
        foreach (var frame in _s.Frames.Values.OrderBy(f => f.Id.Length).ThenBy(f => f.Id, StringComparer.Ordinal))
        {
            if (!_wf.Nodes.TryGetValue(frame.Node, out var node) || MovedUnder(frame.Node, frame.Parent)) return frame;
            if (frame.ActivityType is { } started && started != TypeKey(node)) return frame;
            foreach (var wait in waits[frame.Id])
                if (wait.Kind == "job" ? !node.Background :
                    node.Background || node.Hosted?.Waiting != true && !typeof(IStateful).IsAssignableFrom(node.Type)) return frame;
            if (withChildren.Contains(frame.Id) && !typeof(CompositeActivity).IsAssignableFrom(node.Type)) return frame;
        }
        foreach (var work in _s.Agenda.Where(w => !w.Resume && (!_wf.Nodes.ContainsKey(w.Node!) || MovedUnder(w.Node!, w.Parent))))
            return new Frame { Id = work.Frame, Node = work.Node!, Parent = work.Parent, Tag = work.Tag, Scope = work.Scope, Attempt = work.Attempt, LiveScope = work.LiveScope, LexicalScope = work.LexicalScope };
        return null;
    }

    /// <summary>
    /// What a frame records as its activity type: the CLR type's full name, and for an installed activity the activity it
    /// runs. Moving a built-in activity to another namespace, or mapping its catalog alias to another type, therefore ends
    /// the in-flight frames of that node; acceptable before the first stable release (ADR 0101 decision 4).
    /// </summary>
    internal static string TypeKey(Node node) => node.Hosted is { } hosted
        ? node.Type.FullName + ":" + hosted.Activity
        : node.Type.FullName!;

    private bool EndOnSavedStateMismatch(Frame frame)
    {
        EndOnChangedMaterial("Saved workflow", frame);
        return true;
    }

    /// <summary>
    /// Why saved recovery material can differ from the workflow's: the instance was saved by an earlier build, whose
    /// material lacks what this build describes (an incident strategy, null contracts, capture conversions), or the
    /// workflow it runs changed. Before the first stable release no instance is carried across builds (ADR 0101 decision 4).
    /// </summary>
    private const string MaterialChanged = " The instance was saved by an earlier build of this host, or by an earlier version of its workflow, and its saved " +
        "description of the workflow no longer matches this one, so the step cannot run again. Start a new instance.";

    private async ValueTask ResumeAsync(Work work)
    {
        if (!_s.Waits.TryGetValue(work.Wait!, out var wait) || !_s.Frames.TryGetValue(wait.Frame, out var frame)) return;
        if (frame.RecoveryStateful && frame.Id != work.Frame) throw new InvalidOperationException("Invalid native qualified resume ownership.");
        // The node exists and still resumes (SavedStateMismatch, at the start of the turn). A step saved with recovery
        // material that no longer matches, or whose kind no longer recovers, cannot run again: the run ends faulted, once.
        // The delivered wait goes first, as delivered.
        var node = _wf.Nodes[frame.Node];
        if (frame.RecoveryStateful && (!RecoverableKind(node) || !JsonNode.DeepEquals(frame.RecoveryMaterial, NativeRecoveryMaterial.Describe(_wf))))
        {
            _s.Waits.Remove(work.Wait!);
            Unregister(work.Wait!, wait, cancel: false);
            EndOnChangedMaterial("Suspended recovery", frame);
            return;
        }
        _s.Waits.Remove(work.Wait!);
        KeepWaitReceipt(frame, work.Wait!, wait, work.EventDeliveryId);
        if (wait.OpeningWaitPrefix is { } openingPrefix)
            frame.OpeningWait = new(wait.PublicWaitId ?? work.Wait!, openingPrefix);
        Unregister(work.Wait!, wait, cancel: false);
        foreach (var (id, other) in _s.Waits.Where(w => w.Value.Frame == frame.Id).ToList())     // an activity resumes once
        {
            _s.Waits.Remove(id);
            Unregister(id, other, cancel: true);
        }
        // The first valid delivery owns this occurrence. Already queued duplicates cannot keep a fault runnable.
        if (frame.RecoveryStateful) _s.Agenda.RemoveAll(w => w.Resume && w.Frame == frame.Id);
        if (wait.Kind == "child") turn.Record($"r:{work.Wait}:{wait.Key}:{work.Payload?["Child"]}");
        _s.Frames.Remove(frame.Id);
        if (node.PreExecutionRefusal is { } refused)
        {
            Fail(frame, refused);
            return;
        }
        if (node.Background)
        {
            var finished = Values.To<Contract.JobFinished>(work.Payload)!;
            // A job whose deadline passed completes an activity that names a timeout outcome.
            if (finished.Error == "timeout" && node.BackgroundPlacement is { TimeoutOutcome: { } timedOut })
                await ApplyAsync(frame, new Transition(TransitionKind.Complete, null, timedOut));
            else if (finished.Error is { } error) Fail(frame, new ActivityFault("job", error));
            else if (System.Text.Json.JsonSerializer.Deserialize<BackgroundResult>(finished.Result!)! is var r)
                await ApplyAsync(frame, new Transition(r.Kind, r.Result, r.Outcome, r.Fault, Outcomes: r.Outcomes));
            return;
        }
        if (node.Type == typeof(RegisteredLeaf) && node.Hosted is { Waiting: true } registration)
        {
            var result = wait.Kind == RegisteredWork.Kind ? Values.To<Contract.JobFinished>(work.Payload) : null;
            var error = wait.PendingRegisteredWork is not null ? "timeout" : result?.Error;
            if (error is not null)
            {
                var timedOut = error == "timeout";
                Fail(frame, new ActivityFault(timedOut ? "hosted.work-timeout" : "hosted.work-failed",
                    timedOut ? "The activity's background work did not finish in time." : "The activity's background work failed."));
                return;
            }
            var stored = frame.RecoveryInputs ?? frame.RegisteredWaitInputs;
            if (stored is null)
            {
                Fail(frame, new ActivityFault("hosted.state-invalid", "The waiting activity has no committed input snapshot."));
                return;
            }
            var inputs = (JsonObject)stored.DeepClone();
            var payload = result is not null ? Values.Parse(result.Result) : work.Payload;
            if (wait.Kind == "child" && payload is JsonObject finishedChild)
            {
                var childStatus = finishedChild["Status"]?.GetValue<string>();
                var resultPayload = new JsonObject
                {
                    ["runId"] = finishedChild["Child"]?.DeepClone(),
                    ["status"] = childStatus,
                    ["output"] = childStatus == nameof(Contract.ActorStatus.Finished) ? finishedChild["Output"]?.DeepClone() : null
                };
                if (ChildTerminalReceipt.Read(finishedChild["Terminal"]?.ToJsonString()) is { } receipt)
                    resultPayload["terminal"] = new JsonObject
                    {
                        ["incidentCount"] = receipt.IncidentCount,
                        ["incidentIds"] = JsonSerializer.SerializeToNode(receipt.IncidentIds),
                        ["incidentsTruncated"] = receipt.IncidentsTruncated
                    };
                payload = resultPayload;
            }
            var callback = new RegisteredWaitCallback(frame.State, payload);
            var resumeContext = Context(frame);
            var registeredTransition = await InvokeAuthored(frame, () => RegisteredLeaf.ExecuteAsync(registration, inputs, resumeContext, callback));
            if (registeredTransition.Kind is TransitionKind.Complete or TransitionKind.Suspend)
                frame.RegisteredWaitIterationPath ??= resumeContext.IterationPath;
            await ApplyAsync(frame, registeredTransition);
            return;
        }
        // The wait and the frame are gone by now, so a host expression that fails here faults the frame directly.
        IStateful? activity;
        try
        {
            activity = (IStateful?)CreateActivity(frame, node, frame.RecoveryStateful ? (JsonObject)frame.RecoveryInputs!.DeepClone() : null,
                new FrameScope(this, frame, resuming: true));
        }
        catch (NativeExpressionException failed) { Fail(frame, ExpressionFault(frame, failed)); return; }
        if (activity is null) return;
        var context = Context(frame);
        var state = frame.RecoveryStateful ? frame.State?.DeepClone() : frame.State;
        var transition = await InvokeAuthored(frame, () => activity.ResumeAsync(context, state, work.Payload));
        await ApplyAsync(frame, transition);
    }

    private ActivityContext Context(Frame frame)
    {
        var path = IterationPath(frame);
        var node = _wf.Nodes[frame.Node];
        var state = StepStateFor(frame);
        return new(turn.Actor, frame.Id, frame.Node, frame.Attempt, cancellationToken, frame.OperationKey, frame.RetrySource, path, EffectKeyOf(frame, path))
        {
            Scripts = options.Scripts,
            StepState = state,
            HasPublishedVariableAccess = state is not null && node.Script is not null,
            HasPublishedWorkflowStateAccess = state?.HasWorkflowStateAccess == true,
            UndefinedAsNull = _wf.UndefinedAsNull,
            DefaultOnNull = _wf.DefaultOnNull,
            OnWarning = warning => Warn(frame, warning),
            ExactStart = node.Hosted is not null ? turn.ExactStart : null,
            ConsoleOutput = options.ConsoleOutput,
            RunRegisteredLeaf = options.RunRegisteredLeaf,
            Tenant = turn.Tenant
        };
    }

    // ---- the effect key (round 5 C) ----------------------------------------------------------------------------------

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, CompositeActivity> IterationProbes = new();
    private static long _unstableKeys;
    private readonly long _unstableStamp = Interlocked.Increment(ref _unstableKeys);   // MUTATION: one value per turn, so a resend in another turn carries another key

    /// <summary>
    /// Which activation of its node this frame is, within the instance: for every frame on the way from the root to it,
    /// what its parent says the child's iteration is (<see cref="CompositeActivity.IterationOf"/>, from the parent's
    /// committed state: a ForEach index, a While pass, a Flowchart round) and, for a retried activity, its retry
    /// generation. Root first, <c>parent=iteration</c> segments joined by dots; <see cref="Kernel.Model.Contracts.EffectKey.RootPath"/> when
    /// nothing repeats it. Frame numbers are not in it: a replay over a longer inbox mints them in another order
    /// (the owner's decision of 16 November).
    /// </summary>
    internal string IterationPath(Frame frame)
    {
        // A registered wait and the work its callbacks issue belong to the iteration that first suspended the frame.
        if (frame.RegisteredWaitIterationPath is { } savedPath) return savedPath;
        var segments = new List<string>();
        for (Frame? f = frame; f is not null; f = f.Parent is { } id ? _s.Frames.GetValueOrDefault(id) : null)
        {
            if (f.RetrySource is not null) segments.Add($"{f.Node}=retry{RetryGeneration(f)}");
            if (f.Parent is not { } parentId || !_s.Frames.TryGetValue(parentId, out var parent)) continue;
            var parentNode = _wf.Nodes[parent.Node];
            // An installed composite answers through the host's runner, which knows the class its node pins (spec 1265).
            var iteration = parentNode.Type == typeof(HostedComposite)
                ? options.HostedComposites?.IterationOf(new HostedComposite { Ref = parentNode.Hosted! }.Composite, parent.State,
                    new NativeChildActivation(f.Id, f.Node, f.Tag, f.Scope ?? f.LiveScope))
                : IterationProbes.GetOrAdd(parentNode.Type, static t => (CompositeActivity)Activator.CreateInstance(t)!)
                    .IterationOf(parent.State, f.Tag, f.Scope ?? f.LiveScope, f.LexicalScope);
            if (iteration is not null) segments.Add($"{parent.Node}={iteration}");
        }
        if (segments.Count == 0) return Kernel.Model.Contracts.EffectKey.RootPath;
        segments.Reverse();
        return string.Join('.', segments);
    }

    /// <summary>
    /// How many retries lie between the original activation and this successor frame, from the committed lineage: the
    /// receipt that made this frame the successor of its source, then the receipt that made that source a successor, and
    /// so on (receipts are only ever added). The MUTATION gives every successor generation 1.
    /// </summary>
    private int RetryGeneration(Frame frame)
    {
        if (Has(NativeFlaw.FlatRetryGeneration)) return 1;
        var generation = 0;
        for (var current = frame.Id; _s.Retries is { } retries && retries.Values.FirstOrDefault(r => r.Successor == current) is { } receipt; current = receipt.Source.Id) generation++;
        return generation;
    }

    /// <summary>The key from committed facts (<see cref="INativeTurn.EffectKey"/>); only the three MUTATIONS derive anything else.</summary>
    private string EffectKeyOf(Frame frame, string path)
    {
        if (Has(NativeFlaw.NodelessEffectKey)) return turn.EffectKey("node", path, frame.Attempt);
        if (Has(NativeFlaw.PathlessEffectKey)) return turn.EffectKey(frame.Node, Kernel.Model.Contracts.EffectKey.RootPath, frame.Attempt);
        // MUTATION: on a first attempt (no redelivery hint) iteration 1 takes iteration 2's key and 2 takes 1's; the replay
        // after a lost first attempt derives the right keys, so the wrong ones live only in turns that never landed.
        if (Has(NativeFlaw.FreshTurnSwapsLoopKeys) && !turn.MayHaveRun()) path = path.Replace("loop=1", "loop=#").Replace("loop=2", "loop=1").Replace("loop=#", "loop=2");
        var key = turn.EffectKey(frame.Node, path, frame.Attempt);
        return Has(NativeFlaw.UnstableEffectKey) ? key + "." + _unstableStamp : key;
    }

    // ---- transitions -------------------------------------------------------------------------------------------------

    private async ValueTask ApplyAsync(Frame frame, Transition t)
    {
        // A script step's writes apply only with its completion (spec 1264): cancelled, it applies none. A script step never
        // suspends, so its state is dropped on suspension too; ADR 0090 decision 6 would commit the changes up to a suspension,
        // which a suspending step that uses a step state would have to do here.
        if (t.Kind != TransitionKind.Complete) TakeStepState(frame);
        // A step's Cancel ends the run Cancelled (#6739, FC-8): nothing after the step runs, its effects are not made, and every
        // frame and wait of the run is cancelled with it, as a run Cancel does.
        if (t.Kind == TransitionKind.Cancel)
        {
            // A leaf's frame is not in Frames while its transition applies, so the run's cancel would not record it.
            CloseInbox(frame.Id, "cancelled");
            _s.Frames.Remove(frame.Id);
            turn.RecordFrameOutcome(NativeJournalKind.Cancelled, frame);
            CancelWorkflow();
            return;
        }
        // Each child the transition starts, read off the host once: that answer both checks the start and makes it.
        var children = ChildTargets(frame, t, out var refused);
        if (refused is not null)
        {
            Fail(frame, refused);
            return;
        }
        if (children is not null)
        {
            var (normalized, rejection) = await PrepareChildStartsAsync(t, children);
            if (rejection is not null)
            {
                Fail(frame, rejection);
                return;
            }
            t = normalized;
        }
        if (t.Kind == TransitionKind.Complete && t.Effects?.OfType<ExitEffect>().FirstOrDefault() is { } exit)
        {
            foreach (var effect in t.Effects) if (effect is not ExitEffect) Do(frame, effect, children);
            // An exit ends the workflow without completing the step: no script step exits, so a step state is dropped here.
            TakeStepState(frame);
            Exit(frame, exit);
            return;
        }
        if (t.Triggers?.Any(trigger => trigger is RegisteredWorkTrigger) == true && options.RunRegisteredWork is null)
        {
            Fail(frame, new ActivityFault("hosted.work-unavailable", "This host does not run registered activity work."));
            return;
        }
        if (t.Effects?.Any(effect => effect is DetachedRegisteredWorkEffect) == true &&
            (!options.DetachedRegisteredWork || _s.Mode == Modes.Ephemeral || turn.TestScopeId is not null))
        {
            Fail(frame, new ActivityFault("hosted.work-unavailable", "This run cannot start detached activity work."));
            return;
        }
        if (ExceedsTrackedWaitLimit(t.Triggers) && await ExceedsTrackedWaitLimitAfterAcknowledgmentsAsync(t.Triggers))
        {
            Fail(frame, new ActivityFault("hosted.wait-capacity", "The activity's event-key namespace has reached its limit of outstanding waits."));
            return;
        }
        foreach (var effect in t.Effects ?? [])
        {
            if (Do(frame, effect, children) is not { } childId) continue;
            if (effect is DispatchEffect { RunIdResultMember: { } member })
                ((JsonObject)t.Result!)[member] = childId;
        }
        switch (t.Kind)
        {
            case TransitionKind.Complete: Complete(frame, t.Outcome, t.Result, t.Outcomes, explicitNull: t.HasExplicitNullResult); break;
            case TransitionKind.Fault: Fail(frame, t.Fault!); break;
            case TransitionKind.Suspend:
                frame.State = t.State;
                _s.Frames[frame.Id] = frame;
                foreach (var trigger in t.Triggers ?? []) Register(frame, trigger, children);
                frame.OpeningWait = null;
                break;
        }
    }

    private async ValueTask<(Transition Transition, ActivityFault? Refusal)> PrepareChildStartsAsync(Transition transition,
        IReadOnlyDictionary<(string Definition, string? ReferenceInput), ChildWorkflowTarget> children)
    {
        var testRun = turn.TestScopeId is not null;
        var preparePublished = options.PreparePublishedChildStart;
        List<Trigger>? triggers = null;
        List<Effect>? effects = null;
        foreach (var trigger in transition.Triggers ?? [])
        {
            if (trigger is not ChildTrigger child || !testRun && (child.ReferenceInput is null || preparePublished is null))
            {
                (triggers ??= []).Add(trigger);
                continue;
            }

            var (inputs, mode, refusal) = await Prepare(children[(child.Workflow, child.ReferenceInput)], child.Input);
            if (refusal is not null) return (transition, refusal);
            (triggers ??= []).Add(child with { Input = inputs, Mode = mode ?? child.Mode });
        }
        foreach (var effect in transition.Effects ?? [])
        {
            if (effect is not DispatchEffect { ReferenceInput: not null } detached || preparePublished is null)
            {
                (effects ??= []).Add(effect);
                continue;
            }

            var (inputs, mode, refusal) = await Prepare(children[(detached.Workflow, detached.ReferenceInput)], detached.Input);
            if (refusal is not null) return (transition, refusal);
            (effects ??= []).Add(detached with { Input = inputs, Mode = mode ?? detached.Mode });
        }
        return (transition with { Triggers = triggers, Effects = effects }, null);

        async ValueTask<(JsonObject? Inputs, string? Mode, ActivityFault? Refusal)> Prepare(
            ChildWorkflowTarget target, JsonNode? input)
        {
            if (target.InputSelection is { } selection && input is null or JsonObject)
            {
                if (!testRun && preparePublished is not null)
                    return await preparePublished(selection, input as JsonObject, cancellationToken);
                if (testRun && options.PrepareTestRunChildStart is { } prepareTestRun)
                    return await prepareTestRun(selection, input as JsonObject, cancellationToken);
            }
            return (null, null, new(testRun ? "dispatch.test.invalid-input" : "dispatch.input.invalid",
                "The host could not validate the input object against an exact published child."));
        }
    }

    // The four registered waits share this path, independent of the installed module.
    private void Register(Frame frame, Trigger trigger, IReadOnlyDictionary<(string Definition, string? ReferenceInput), ChildWorkflowTarget>? children)
    {
        var id = NewId("w");
        switch (trigger)
        {
            case KeyTrigger registeredKey:
                string? publicWaitId = null;
                if (registeredKey.TracksResumption && frame.OpeningWait is { } opening && Prefix(registeredKey.Key) == opening.Prefix)
                {
                    publicWaitId = opening.Id;
                    frame.OpeningWait = null;
                }
                if (registeredKey.MatchStamp is { } stamp)
                    id += "/match/" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(stamp)));
                _s.Waits[id] = new WaitEntry(frame.Id, "event", registeredKey.Key)
                {
                    AllowsTestDelivery = registeredKey.AllowsTestDelivery,
                    TracksResumption = registeredKey.TracksResumption,
                    PublicWaitId = publicWaitId,
                    CorrelationKey = registeredKey.CompatibilityKey,
                    Expires = registeredKey.MatchDeadline is { } deadline
                        ? deadline.ToUnixTimeMilliseconds() + (deadline.UtcTicks % TimeSpan.TicksPerMillisecond == 0 ? 0 : 1)
                        : null
                };
                turn.Subscribe(registeredKey.Key, id);
                if (registeredKey.CompatibilityKey is { } alias) turn.Subscribe(alias, id);
                break;
            case RegisteredWorkTrigger work:
                RegisterWork(frame, id, work);
                break;
            case TimerTrigger t:
                // The key is the timer message's id, so that a cancel can take it back (friction F-N4, fixed in the merge).
                var issuedAt = turn.Now;
                if (System.Diagnostics.Activity.Current is { IsAllDataRequested: true } trace)
                    trace.AddEvent(new ActivityEvent("native.timer.issued", tags: new ActivityTagsCollection
                    {
                        { "actor", turn.Actor.Id }, { "issuedAt", issuedAt }
                    }));
                var dueAt = t.DueAt ?? checked(issuedAt + t.Milliseconds);
                _s.Waits[id] = new WaitEntry(frame.Id, "timer", turn.SendToSelf(NativeKinds.Timer, new TimerFired(id), dueAt))
                    { Due = turn.SavesWaitRecipes ? dueAt : null };
                break;
            case ChildTrigger c:
                var target = children![(c.Workflow, c.ReferenceInput)] with { CorrelationId = c.CorrelationId ?? _s.CorrelationId };
                var child = turn.StartChild(frame.Id, target, c.Mode, c.Input as JsonObject);
                _s.Waits[id] = child;
                turn.Record($"s:{frame.Id}:{child.Key}");
                break;
            default:
                throw new InvalidOperationException($"Unsupported wait trigger '{trigger.GetType().Name}'.");
        }
    }

    internal const string UnpublishedFaultCode = "dispatch.unpublished";
    internal const string AmbiguousFaultCode = "dispatch.ambiguous";

    /// <summary>
    /// The workflow each child start of <paramref name="t"/> starts, by the id its Dispatch names. A Dispatch names a
    /// definition or a workflow, and the host says which workflow serves a definition (<see cref="NativeExecutionOptions.ServedWorkflow"/>),
    /// read once per id here. On a publishing host, a Dispatch the host serves nothing for, and whose id the registry does not
    /// hold, is refused with the fault returned, as is one several serve; nothing starts then.
    /// </summary>
    private Dictionary<(string Definition, string? ReferenceInput), ChildWorkflowTarget>? ChildTargets(Frame frame, Transition t, out ActivityFault? refused)
    {
        refused = null;
        Dictionary<(string Definition, string? ReferenceInput), ChildWorkflowTarget>? targets = null;
        if (turn.TestScopeId is not null && t.Effects?.Any(effect => effect is DispatchEffect) == true)
        {
            refused = new ActivityFault("dispatch.test.detached", "Dispatch Workflow must wait for completion in this Test Run.");
            return null;
        }
        var named = (t.Triggers ?? []).OfType<ChildTrigger>().Select(child => (Definition: child.Workflow, child.ReferenceInput))
            .Concat((t.Effects ?? []).OfType<DispatchEffect>().Select(dispatch => (Definition: dispatch.Workflow, dispatch.ReferenceInput)));
        var node = _wf.Nodes[frame.Node];
        foreach (var (id, reference) in named)
        {
            targets ??= new();
            var key = (id, reference);
            if (targets.ContainsKey(key)) continue;
            if (reference is not null && node.WorkflowReferencePins.TryGetValue(reference, out var exact) && exact.Definition == id)
            {
                targets[key] = turn.TestScopeId is not null ? new(exact.ArtifactId, TestRunChild: exact) :
                    new(exact.ArtifactId) { PublishedPin = exact };
                continue;
            }
            if (turn.TestScopeId is not null)
            {
                if (node.TestRunChild is not { } child || child.Definition != id.Trim())
                {
                    refused = new ActivityFault(UnpublishedFaultCode,
                        $"Dispatch Workflow names definition '{id}', which has no exact child executable in this Test Run.");
                    return null;
                }
                targets[key] = new(child.ArtifactId, TestRunChild: child);
                continue;
            }
            if (options.ServedWorkflow is not { } served)
            {
                targets[key] = Registered(id);
                continue;
            }
            var answer = served(id);
            if (answer.Workflow is { } workflow)
                targets[key] = answer.Selected is { } selected ? new(workflow, selected) : Registered(workflow);
            else if (answer.Several)
            {
                refused = new ActivityFault(AmbiguousFaultCode,
                    $"Definition '{id}' is published in several channels and none is 'default'. Publish it to the default channel.");
                return null;
            }
            else if (registry.TryGet(id, out var registered)) targets[key] = new(id, registered);
            else
            {
                refused = new ActivityFault(UnpublishedFaultCode,
                    $"Dispatch Workflow names definition '{id}', which is not published on this host. Publish it, then run the workflow again.");
                return null;
            }
        }
        return targets;

        ChildWorkflowTarget Registered(string workflow) =>
            new(workflow, registry.TryGet(workflow, out var registered) ? registered : null);
    }

    private void Unregister(string id, WaitEntry wait, bool cancel)
    {
        switch (wait.Kind)
        {
            case "event":
                turn.Unsubscribe(wait.Key, id);
                if (wait.CorrelationKey is { } correlationKey) turn.Unsubscribe(correlationKey, id);
                break;
            case "job" or RegisteredWork.Kind when cancel && wait.PendingRegisteredWork is null:
                // An issued result can already have settled in a prior Durable turn while its resume remains queued.
                if (options.MaxOutstandingJobs != int.MaxValue && !_releasedJobSlots.Contains(wait.Key) &&
                    !_s.Agenda.Exists(work => work.Resume && !work.Gone && work.Wait == id))
                    (_s.RetiredJobSlots ??= new(StringComparer.Ordinal)).Add(wait.Key);
                turn.CancelJob(wait.Key);
                break;
            case "child" when cancel:
                turn.CancelChild(wait);
                break;
            case "timer" when cancel && wait.Key.Length > 0: turn.Recall(wait.Key); break;      // its row goes with this commit
        }
    }

    /// <returns>The run a dispatch effect started; null for any other effect.</returns>
    private string? Do(Frame frame, Effect effect, IReadOnlyDictionary<(string Definition, string? ReferenceInput), ChildWorkflowTarget>? children)
    {
        switch (effect)
        {
            case PublishKeyEffect { LocalOnly: true } published:
                turn.SendToSelf(NativeKinds.LocalKey, new LocalKeyPublished(published.Key, published.Payload));
                break;
            case PublishKeyEffect published:
                turn.Publish(published.Key, published.Payload?.ToJsonString(), options.EventWindow);
                break;
            case DispatchEffect d:
            {
                // A detached start (friction F-N5, fixed in the merge): no parent, and minted here, so no read.
                var child = turn.StartDetached(children![(d.Workflow, d.ReferenceInput)] with { CorrelationId = d.CorrelationId ?? _s.CorrelationId }, d.Mode, d.Input as JsonObject);
                turn.Record($"d:{frame.Id}:{child.Id}");
                return child.Id;
            }
            case DetachedRegisteredWorkEffect work:
                StartDetachedActivityWork(frame, work, EffectKeyOf(frame, IterationPath(frame)));
                break;
            case RegisteredResponseEffect response:
                turn.Emit("response", response.Item);
                break;
            default:
                throw new InvalidOperationException($"Unsupported activity effect '{effect.GetType().Name}'.");
        }
        return null;
    }

    /// <summary>
    /// A graph Complete's exit: the leaf completes in this turn without telling its parent, so nothing after it runs,
    /// and its nearest enclosing boundary takes the exit, which ends the rest of its body in the same commit.
    /// </summary>
    private void Exit(Frame frame, ExitEffect exit)
    {
        var boundary = ParentOf(frame);
        while (boundary is not null && !typeof(IExitBoundary).IsAssignableFrom(_wf.Nodes[boundary.Node].Type)) boundary = ParentOf(boundary);
        if (boundary is null)
        {
            Fail(frame, new ActivityFault(GraphActivity.CompleteOutsideFaultCode, $"Complete node '{frame.Node}' has no enclosing GraphActivity."));
            return;
        }
        CloseInbox(frame.Id, "completed");
        _s.Frames.Remove(frame.Id);
        // This step exits its boundary without selecting a local branch. The boundary records its resolved names.
        turn.RecordFrameOutcome(NativeJournalKind.Completed, frame);
        var node = _wf.Nodes[boundary.Node];
        Guard(boundary, () => ((IExitBoundary)RestoreActivity(boundary, node)).OnExit(new CompositeContext(this, boundary, node), exit));
    }

    internal const string CaptureConversionFaultCode = "capture.conversion.failed";

    internal void Complete(Frame frame, string outcome, JsonNode? result, IReadOnlyList<string>? outcomes = null, bool faulted = false,
        bool explicitNull = false)
    {
        RecordStarting();
        if (faulted)
        {
            // A composite that ends faulted (a loop whose body faulted, ADR 0101 decision 3) produced nothing: no capture is
            // converted, checked or written, and it is journaled as faulted, as its parent hears it. Its incident is on the
            // step that faulted, not on it.
            CloseInbox(frame.Id, "faulted");
            _s.Frames.Remove(frame.Id);
            CancelChildren(frame.Id);
            DisposeLexicalScopes(frame.Id);
            turn.RecordFrameOutcome(NativeJournalKind.Faulted, frame);
            NotifyParent(frame, outcome, null, outcomes, faulted: true);
            return;
        }
        // A script step's own writes (spec 1264), taken now so that a step that faults below drops them unapplied.
        var script = TakeStepState(frame);
        // A capture's conversion is applied before anything is written, so a value that does not convert faults the
        // activity whole: no capture of it is written and nothing follows it. An activity that produced nothing (a
        // request that timed out) captures nothing to convert: null stays null.
        var node = _wf.Nodes[frame.Node];
        var preserveAbsent = node.Hosted?.PreserveAbsentCaptures ?? node.PrototypeAbsentCaptures;
        bool MissingCapture(string path) => result is JsonObject written && preserveAbsent.Any(member =>
            !written.ContainsKey(member) && (path == member || path.StartsWith(member + ".", StringComparison.Ordinal)));

        Dictionary<string, JsonNode?>? parsed = null;
        foreach (var (variable, conversion) in _wf.Nodes[frame.Node].CaptureConversions.OrderBy(capture => capture.Key, StringComparer.Ordinal))
        {
            if (!node.Captures.TryGetValue(variable, out var from) || MissingCapture(from)) continue;
            try { (parsed ??= new(StringComparer.Ordinal))[variable] = Conversions.Apply(conversion, Values.Path(result, from)); }
            catch (NativeConversionException refused)
            {
                Fail(frame, new ActivityFault(CaptureConversionFaultCode,
                    $"The value captured into variable '{Shown(Locate(frame, variable).Location, variable)}' does not convert: {refused.Message}."));
                return;
            }
        }
        // A capture's null contract is checked with its conversion, before anything is written (spec 1232, #6794).
        var captured = new List<(string Variable, JsonNode? Value)>();
        foreach (var (variable, path) in node.Captures)
        {
            if (MissingCapture(path)) continue;
            if (!Admits(frame, variable, parsed is not null && parsed.TryGetValue(variable, out var converted) ? converted : Values.Path(result, path)?.DeepClone(), out var written))
                return;
            captured.Add((variable, written));
        }
        // A script step's writes are checked with its captures, before anything is written (spec 1264, ADR 0090 decision 6).
        List<(string Variable, JsonNode? Value)>? scripted = null;
        if (script is not null && (scripted = CheckScriptWrites(frame, script)) is null) return;
        // Under Fault, a lost update refuses the whole step before any of its writes applies (spec 1221 FR-012, #6796).
        if (RefusesLostUpdate(frame, captured.Select(write => write.Variable).Concat(scripted?.Select(write => write.Variable) ?? []))) return;
        if (script is not null && !ApplyScriptState(frame, script)) return;
        CloseInbox(frame.Id, "completed");
        _s.Frames.Remove(frame.Id);
        CancelChildren(frame.Id);
        DisposeLexicalScopes(frame.Id);
        if (result is not null) _s.Results[frame.Node] = result;
        // The script's writes first and the captures last, so a capture of the same variable wins (ADR 0090 decision 6).
        foreach (var (variable, value) in scripted ?? []) Assign(frame, variable, value);
        foreach (var (variable, value) in captured) Assign(frame, variable, value);
        turn.RecordFrameOutcome(NativeJournalKind.Completed, frame, outcomes ?? [outcome]);
        NotifyParent(frame, outcome, result, outcomes, explicitNull: explicitNull);
    }

    private void NotifyParent(Frame frame, string outcome, JsonNode? result, IReadOnlyList<string>? outcomes = null, bool faulted = false,
        bool explicitNull = false)
    {
        if (frame.Parent is null)
        {
            if (turn.TestScopeId is not null && _wf.ReturnRootResult && frame.Node == _wf.Root.Id)
            {
                var tested = new JsonObject
                {
                    ["outputs"] = _wf.RootOutputPaths is { } paths ? RootOutputs(paths, result, explicitNull)
                        : result?.DeepClone() ?? new JsonObject(),
                    // A root that faulted under ContinueWithIncidents ended with no outcome (ADR 0101 decision 3).
                    ["outcome"] = faulted ? null : JsonValue.Create(outcome)
                };
                // A selection of several outcomes, or none, is reported whole beside the first.
                if (outcomes is not null) tested["outcomes"] = new JsonArray([.. outcomes.Select(name => (JsonNode?)JsonValue.Create(name))]);
                if (_wf.Root.ResultStorage is { Count: > 0 } stored && tested["outputs"] is JsonObject outputs)
                {
                    var recorded = tested.DeepClone();
                    recorded["outputs"] = stored.ContainsKey("") ? new JsonObject() : Recordable(outputs, stored);
                    turn.RecordOutput(recorded);
                }
                End(Contract.ActorStatus.Finished, null, tested);
            }
            else
                Finish();
            return;
        }
        // A parent that ended in an incident (#6727) hears of no child.
        if (!_s.Frames.TryGetValue(frame.Parent, out var parent) || parent.Incident is not null) return;
        var node = _wf.Nodes[parent.Node];
        // A composite that rebinds its inputs can fail here during expression evaluation.
        Guard(parent, () =>
        {
            var composite = (CompositeActivity)RestoreActivity(parent, node);
            composite.OnChildCompleted(new CompositeContext(this, parent, node), new ChildCompleted(frame.Id, frame.Node, outcome, result, frame.Tag, outcomes) { Faulted = faulted });
        });
    }

    // An output the activity did not produce is left out; one it produced as null stays null.
    private static JsonObject RootOutputs(IReadOnlyDictionary<string, string> paths, JsonNode? result, bool explicitNull)
    {
        var outputs = new JsonObject();
        if (result is null && !explicitNull) return outputs;
        foreach (var (key, path) in paths.OrderBy(output => output.Key, StringComparer.Ordinal))
            if (Values.TryPath(result, path, out var value))
                outputs.Add(key, value?.DeepClone());
        return outputs;
    }

    /// <summary>A threshold join fired: record it once, complete the composite, cancel what still runs under it.</summary>
    internal void Join(Frame frame)
    {
        RecordStarting();
        turn.Record($"j:{frame.Id}");
        if (!Has(NativeFlaw.JoinWithoutGuard))
        {
            Complete(frame, "Done", null);
            return;
        }
        turn.RecordFrameOutcome(NativeJournalKind.Completed, frame, ["Done"]);     // MUTATION: the parent hears of it, the frame and its branches live on
        NotifyParent(frame, "Done", null);
    }

    internal void RecordJoin(Frame frame, string node) => Record($"j:{frame.Id}:{node}");

    internal void Record(string entry)
    {
        RecordStarting();
        turn.Record(entry);
    }

    // The job timeout a background activity takes from one of its inputs, else its declared default.
    private TimeSpan? TimeoutInput(Node node, JsonObject inputs)
    {
        if (node.BackgroundPlacement is not { } background) return null;
        // An unbound or refused timeout, or no timeout input at all, takes the default (the activity faults on a refused one
        // when its job runs).
        if (background.TimeoutInput is { } input && inputs[input] is { } value)
        {
            // Without a reader the author's timeout would be silently replaced by the default.
            var read = options.ReadBackgroundTimeout ?? throw new InvalidOperationException("This host does not read background timeouts.");
            if (read(value) is { } given) return given;
        }
        return background.DefaultTimeoutMilliseconds > 0 ? TimeSpan.FromMilliseconds(background.DefaultTimeoutMilliseconds) : null;
    }

    internal void Fail(Frame frame, ActivityFault fault)
    {
        RecordStarting();
        TakeStepState(frame);
        if (CaptureIntervention(frame, fault) || RaiseIncident(frame, fault)) return;
        CloseInbox(frame.Id, "faulted");
        _s.Frames.Remove(frame.Id);
        CancelChildren(frame.Id);
        DisposeLexicalScopes(frame.Id);
        turn.RecordFrameOutcome(NativeJournalKind.Faulted, frame);
        if (frame.Parent is null || !_s.Frames.TryGetValue(frame.Parent, out var parent))
        {
            if (frame.Parent is null) End(Contract.ActorStatus.Faulted, fault.Code, Values.From(fault));
            return;
        }
        var node = _wf.Nodes[parent.Node];
        Guard(parent, () =>
        {
            var composite = (CompositeActivity)RestoreActivity(parent, node);
            composite.OnChildFaulted(new CompositeContext(this, parent, node), new ChildFaulted(frame.Id, frame.Node, fault, frame.Tag));
        });
    }

    internal string Schedule(Frame parent, Node child, string? tag, IReadOnlyDictionary<string, JsonNode?>? scope, string? lexicalScope = null,
        bool retryable = false)
    {
        RecordStarting();
        if (lexicalScope is not null) _ = LexicalScopes.Accessible(_s, parent.Id, lexicalScope);
        if (retryable) EnableSelectiveRetry();
        var work = new Work { Frame = NewId("f"), Node = child.Id, Parent = parent.Id, Tag = tag, LexicalScope = lexicalScope,
            SelectiveRetry = retryable || parent.SelectiveRetry };
        if (scope is not null)
        {
            if (Has(NativeFlaw.ScopeInMemory)) work.LiveScope = new(scope);     // MUTATION: the iteration scope is not in the row
            else work.Scope = new(scope);
        }
        _s.Agenda.Add(work);
        return work.Frame;
    }

    /// <summary>The children of a frame that run or are scheduled, with the tags they were scheduled with.</summary>
    internal IReadOnlyList<(string Frame, string? Tag)> RunningWithTags(string frame) =>
        [.. _s.Frames.Values.Where(f => f.Parent == frame && f.Incident is null).Select(f => (f.Id, f.Tag)), .. _s.Agenda.Where(w => !w.Resume && !w.Gone && w.Parent == frame).Select(w => (w.Frame, w.Tag))];

    /// <summary>The node whose start trigger is still to be delivered, if any.</summary>
    internal string? PendingTrigger =>
        _s.Trigger is not null || _s.EmptyEventStartPending ? _s.TriggerNode : null;

    /// <summary>The children of a frame that run or are scheduled, with their nodes, tags and iteration variables.</summary>
    internal IReadOnlyList<NativeChildActivation> Activations(string frame) =>
        [.. _s.Frames.Values.Where(f => f.Parent == frame && f.Incident is null).Select(f => new NativeChildActivation(f.Id, f.Node, f.Tag, f.Scope ?? f.LiveScope)),
         .. _s.Agenda.Where(w => !w.Resume && !w.Gone && w.Parent == frame).Select(w => new NativeChildActivation(w.Frame, w.Node!, w.Tag, w.Scope ?? w.LiveScope))];

    /// <summary>Whether a frame still runs: it has not completed, faulted or been cancelled in this turn.</summary>
    internal bool Live(Frame frame) => _s.Frames.TryGetValue(frame.Id, out var live) && ReferenceEquals(live, frame) && frame.Incident is null;

    internal INativeHostedComposites? HostedComposites => options.HostedComposites;
    internal bool DefaultOnNull => _wf.DefaultOnNull;

    internal IReadOnlyList<string> Running(string frame) =>
        [.. _s.Frames.Values.Where(f => f.Parent == frame && f.Incident is null).Select(f => f.Id), .. _s.Agenda.Where(w => !w.Resume && !w.Gone && w.Parent == frame).Select(w => w.Frame)];

    internal void Cancel(string frame)
    {
        if (_s.Frames.Remove(frame, out var f))
        {
            CloseInbox(frame, "cancelled");
            foreach (var (id, wait) in _s.Waits.Where(w => w.Value.Frame == frame).ToList())
            {
                _s.Waits.Remove(id);
                Unregister(id, wait, cancel: true);
            }
            RetainCancellationNotice(f);
            CancelChildren(frame);
            DisposeLexicalScopes(frame);
            // A frame that ended in an incident (#6727) keeps its faulted outcome.
            if (f.Incident is null) turn.RecordFrameOutcome(NativeJournalKind.Cancelled, f);
        }
        _s.Agenda.RemoveAll(w => !w.Resume && w.Frame == frame);
    }

    private List<RegisteredCancellationNotice>? _cancelledWaits;
    private bool _incompatibleCheckpoint;
    private sealed record RegisteredCancellationNotice(Frame Frame, HostedActivityRef Activity, JsonObject Inputs,
        ActivityContext Context, RegisteredWaitCallback Callback);

    private void RetainCancellationNotice(Frame frame)
    {
        if (_incompatibleCheckpoint || frame is not { Incident: null, State: { } state } ||
            _wf.Nodes.GetValueOrDefault(frame.Node) is not { Type: var type, Hosted: { Waiting: true } activity, PreExecutionRefusal: null } ||
            type != typeof(RegisteredLeaf)) return;
        if ((frame.RecoveryInputs ?? frame.RegisteredWaitInputs) is not { } inputs) return;
        (_cancelledWaits ??= []).Add(new(frame, activity, inputs, Context(frame), new(state, null, Cancelled: true)));
    }

    private async ValueTask DeliverCancellationNoticesAsync()
    {
        foreach (var notice in _cancelledWaits ?? [])
        {
            var answer = await RegisteredLeaf.ExecuteAsync(notice.Activity, notice.Inputs, notice.Context, notice.Callback);
            if (answer.Fault is { } fault)
            {
                Warn(notice.Frame, new NativeWarning(fault.Code, fault.Message));
                continue;
            }

            foreach (var effect in answer.Effects ?? [])
            {
                if (effect is DetachedRegisteredWorkEffect work)
                {
                    if (options.DetachedRegisteredWork && _s.Mode != Modes.Ephemeral && turn.TestScopeId is null)
                        StartDetachedActivityWork(notice.Frame, work, notice.Context.EffectKey);
                    else
                        Warn(notice.Frame, new NativeWarning("hosted.work-unavailable", "This run cannot perform detached cancellation work."));
                }
                else Do(notice.Frame, effect, null);
            }
        }
    }

    private void StartDetachedActivityWork(Frame frame, DetachedRegisteredWorkEffect work, string effectKey)
    {
        var id = NewId("work");
        turn.StartDetachedWork(new(turn.Actor.Id, new(work.Name, work.Arguments, frame.Node, id, effectKey + "/work/" + id)));
    }

    private void CancelChildren(string frame)
    {
        foreach (var child in _s.Frames.Values.Where(f => f.Parent == frame).Select(f => f.Id).ToList()) Cancel(child);
        _s.Agenda.RemoveAll(w => !w.Resume && w.Parent == frame);
    }

    private void CancelWorkflow()
    {
        foreach (var frame in _s.Frames.Values.Where(f => f.Parent is null).Select(f => f.Id).ToList()) Cancel(frame);
        End(Contract.ActorStatus.Cancelled, "cancelled", null);
    }

    private void Finish()
    {
        // Under Fault (#6727) a run whose root completes after an incident ends with the first incident's fault.
        if (_s.PendingFault is { } fault)
        {
            _s.PendingFault = null;
            End(Contract.ActorStatus.Faulted, fault.Code, Values.From(fault));
            return;
        }
        var output = _s.Variables.GetValueOrDefault("output");
        if (_wf.OutputStorage.Count != 0 && output is JsonObject outputs) turn.RecordOutput(Recordable(outputs, _wf.OutputStorage));
        // A copy, because the values the state does not keep leave its own output before the state is saved.
        End(Contract.ActorStatus.Finished, null, _keepsStoredValues ? output?.DeepClone() : output);
    }

    private void End(Contract.ActorStatus status, string? subStatus, JsonNode? output)
    {
        foreach (var frame in _s.Frames.Keys.ToList()) Cancel(frame);
        _s.Agenda.Clear();
        _s.RetiredJobSlots = null;
        _status = status;
        if (status == Contract.ActorStatus.Faulted && turn.IsAttachedChild && _s.ChildIncidents is { } receipt)
            turn.SetChildNoticeMetadata(JsonSerializer.Serialize(receipt));
        turn.SetStatus(status, subStatus, output);
    }

    // ---- variables and bindings --------------------------------------------------------------------------------------

    internal JsonNode? Evaluate(Binding binding, IScope scope) => binding switch
    {
        LiteralBinding l => l.Value?.DeepClone(),
        VariableBinding v => Picked(Values.Path(scope.Variable(v.Name), v.Path), v.Member, v, scope)?.DeepClone(),
        InstanceBinding { Field: InstanceField.Id } => JsonValue.Create(turn.Actor.Id),
        InstanceBinding { Field: InstanceField.CorrelationId } => _s.CorrelationId is { } correlation ? JsonValue.Create(correlation) : null,
        HostExpressionBinding h => EvaluateHost(h, scope),
        ResultBinding r => Picked(Values.Path(_s.Results.GetValueOrDefault(r.Node), r.Path), r.Member, r, scope)?.DeepClone(),
        SegmentedResultBinding r => ReadResultSegments(_s.Results.GetValueOrDefault(r.Node), r.Segments)?.DeepClone(),
        ExpressionBinding e => Expression.Evaluate(e.Text, scope),
        ConvertedBinding c => Converted(c, scope),
        _ => throw new InvalidOperationException(binding.ToString()),
    };

    private JsonNode? Picked(JsonNode? source, MemberRead? member, Binding from, IScope scope) =>
        MemberRead.Of(source, member, from, _wf.VariableLabels, scope is FrameScope { Resuming: true });

    private static JsonNode? ReadResultSegments(JsonNode? value, IReadOnlyList<string> segments)
    {
        foreach (var segment in segments)
        {
            if (value is not JsonObject parent || !parent.TryGetPropertyValue(segment, out value)) return null;
        }
        return value;
    }

    // An input's pinned conversion, applied where the input is read. A value that does not convert faults the node.
    private JsonNode? Converted(ConvertedBinding binding, IScope scope)
    {
        var value = Evaluate(binding.Source, scope);
        try { return Conversions.Apply(binding.Conversion, value); }
        catch (NativeConversionException refused)
        {
            throw new NativeExpressionException($"The value{(binding.Part is null ? "" : $" of {binding.Part}")} does not convert: {refused.Message}.", refused) { Code = Conversions.InputFaultCode };
        }
    }

    /// <summary>Records a warning on the frame's execution (#6795). A warning raised before the frame starts is read with it.</summary>
    internal void Warn(Frame frame, NativeWarning warning) => turn.RecordWarning(frame, warning);

    /// <summary>The record of a DefaultOnNull substitution (spec 1232 FR-013, <c>VF-NULL-001</c>), as the designer's runtime words it.</summary>
    internal static NativeWarning NullDefaulted(string target) =>
        new(NullContract.DefaultedCode, $"{target} used its type default because DefaultOnNull is enabled.", Information: true);

    private Frame? ParentOf(Frame frame) => frame.Parent is { } id ? _s.Frames.GetValueOrDefault(id) : null;

    internal JsonNode? Read(Frame? frame, string name)
    {
        foreach (var (at, scope) in VisibleScopeEntries(frame))
            if (scope.TryGetValue(name, out var value)) { NoteRead(frame, at + name, value); return value; }
        // A GraphActivity's body sees only what its boundary declares, as the old core's closed graph scope does.
        if (BodyScope(frame) is not null) return null;
        var read = _s.Variables.GetValueOrDefault(name);
        NoteRead(frame, WorkflowLocation + name, read);
        return read;
    }

    internal JsonNode? Result(string node) => _s.Results.GetValueOrDefault(node);

    /// <summary>
    /// A write goes to the nearest scope that declares the variable, else to the workflow's; inside a GraphActivity's body,
    /// else to the body's own variables, so that nothing outside the boundary changes.
    /// </summary>
    private void Assign(Frame frame, string name, JsonNode? value)
    {
        foreach (var (at, scope) in VisibleScopeEntries(frame))
            if (scope.ContainsKey(name)) { Commit(frame, name, at + name, scope, value); return; }
        if (BodyScopeEntry(frame) is var (body, values)) Commit(frame, name, body + name, values, value);
        else Commit(frame, name, WorkflowLocation + name, _s.Variables, value);
    }

    /// <summary>
    /// A write's null contract (spec 1232, #6794): a null written to a variable whose contract the node carries faults the node
    /// with <c>VF-ACT-004</c>, or, where DefaultOnNull gave the contract a default, writes that.
    /// </summary>
    private bool Admits(Frame frame, string variable, JsonNode? value, out JsonNode? written)
    {
        written = value;
        if (value is not null && value.GetValueKind() != System.Text.Json.JsonValueKind.Null ||
            !_wf.Nodes[frame.Node].NullContracts.TryGetValue(variable, out var contract)) return true;
        if (contract.Default is { } fallback)
        {
            written = fallback.DeepClone();
            Warn(frame, NullDefaulted(contract.Target));
            return true;
        }
        Fail(frame, new ActivityFault(NullContract.RefusedCode, $"{NullContract.RefusedCode}: {contract.Target} does not accept null."));
        return false;
    }
}

/// <param name="resuming">Whether a step that waited reads its inputs again, after its event is consumed (<see cref="MemberRead"/>).</param>
internal sealed class FrameScope(Burst burst, Frame frame, bool resuming = false) : IScope, IVisibleScope
{
    internal Frame Frame => frame;
    internal bool Resuming => resuming;

    public IReadOnlyDictionary<string, JsonNode?> Visible() => burst.VisibleVariables(frame);
    public JsonNode? Variable(string name) => burst.Read(frame, name);
    public JsonNode? Result(string node) => burst.Result(node);
}

/// <summary>What a composite sees: its children, its private state, and the structural requests it may make.</summary>
public sealed partial class CompositeContext
{
    private readonly Burst _burst;
    private readonly Frame _frame;

    internal CompositeContext(Burst burst, Frame frame, Node node) => (_burst, _frame, Node) = (burst, frame, node);

    public Node Node { get; }
    public string FrameId => _frame.Id;
    public bool HasExactIdentity => _burst.HasExactIdentity;
    public IReadOnlyList<Node> Children => Node.Children;
    public IReadOnlyList<string> Running => _burst.Running(_frame.Id);
    internal bool Flawed(NativeFlaw flaw) => _burst.Flawed(flaw);

    public T GetState<T>() where T : new() => Values.To<T>(_frame.State) ?? new T();
    /// <summary>The private state, or null before the first <see cref="SetState{T}"/>.</summary>
    public T? ReadState<T>() where T : class => Values.To<T>(_frame.State);
    /// <summary>The children that run or are scheduled, with their tags.</summary>
    public IReadOnlyList<(string Frame, string? Tag)> RunningWithTags => _burst.RunningWithTags(_frame.Id);
    /// <summary>The node whose start trigger (an HTTP request, an event) is still to be delivered, if any.</summary>
    public string? PendingTrigger => _burst.PendingTrigger;
    public void SetState<T>(T state) => _frame.State = Values.From(state);
    /// <summary>A binding of this node that is no input, evaluated where the node runs, when the composite needs it (a Switch case's condition).</summary>
    internal JsonNode? Evaluate(Binding binding) => _burst.Evaluate(binding, new FrameScope(_burst, _frame));

    // ---- for an installed composite (spec 1265): what the host's runner reads and does through this context ----

    /// <summary>The host's runner for installed composites, or null where the host runs none.</summary>
    internal INativeHostedComposites? HostedComposites => _burst.HostedComposites;
    /// <summary>The structure publication compiled for this node, or null.</summary>
    internal JsonNode? Structure => Node.PreparedStructure ?? Node.Structure;
    /// <summary>The committed state as it is stored, or null before the first write.</summary>
    internal JsonNode? RawState { get => _frame.State; set => _frame.State = value; }
    /// <summary>
    /// This node's input under <paramref name="key"/>, evaluated where the node runs now; null when it is not bound.
    /// <paramref name="admit"/> refuses or replaces the value as part of the read, so a refused one can be repaired and read again.
    /// </summary>
    internal JsonNode? Input(string key, Func<JsonNode?, JsonNode?>? admit = null)
    {
        if (!Node.Inputs.TryGetValue(key, out var binding)) return null;
        // A binding that does not evaluate faults the node naming the input, as a hydrated input's does.
        return _compositeInputReads is { } reads ? reads.Read(key, Read) : Read();

        JsonNode? Read()
        {
            try
            {
                var value = Evaluate(binding);
                return admit is null ? value : admit(value);
            }
            catch (NativeExpressionException failed) when (failed.Input is null) { throw failed.For(key); }
        }
    }
    /// <summary>Whether the workflow replaces a null that a target does not accept by its type's default (spec 1232).</summary>
    internal bool DefaultOnNull => _burst.DefaultOnNull;
    internal void WarnNullDefaulted(string target) => _burst.Warn(_frame, Burst.NullDefaulted(target));
    /// <summary>The children of this frame that run or are scheduled, with their nodes, tags and iteration variables.</summary>
    internal IReadOnlyList<NativeChildActivation> Activations => _burst.Activations(_frame.Id);
    /// <summary>Whether this composite still runs: it has not completed, faulted or been cancelled.</summary>
    internal bool Live => _burst.Live(_frame);

    public string Schedule(Node child, string? tag = null, IReadOnlyDictionary<string, JsonNode?>? scope = null) =>
        ScheduleChild(child, tag, scope, retryable: false);

    internal string ScheduleChild(Node child, string? tag, IReadOnlyDictionary<string, JsonNode?>? scope, bool retryable)
    {
        var owned = Node.CompositeVariables is { Count: > 0 } ? OwnedLexicalScopes().Single() : null;
        return _burst.Schedule(_frame, child, tag, scope, owned, retryable);
    }
    public void Complete(string outcome = "Done", JsonNode? result = null) => _burst.Complete(_frame, outcome, result);

    /// <summary>Completes selecting <paramref name="outcomes"/>: one, several, or none (<see cref="Transition.Outcomes"/>).</summary>
    public void Complete(IReadOnlyList<string> outcomes, JsonNode? result)
    {
        var transition = Transition.Selecting(result, outcomes);
        _burst.Complete(_frame, transition.Outcome, result, transition.Outcomes);
    }
    /// <summary>A step under this composite faulted under ContinueWithIncidents (ADR 0101 decision 3), however deep.</summary>
    public bool DescendantFaulted => _frame.DescendantFaulted;

    /// <summary>
    /// Ends this composite with no outcome, as a faulted child under ContinueWithIncidents ends (ADR 0101 decision 3): its
    /// parent hears <c>Faulted</c> with an empty selection. A loop whose body faulted ends so, rather than start another pass.
    /// </summary>
    public void CompleteFaulted() => _burst.Complete(_frame, Burst.FaultedOutcome, null, [], faulted: true);
    public void Join() => _burst.Join(_frame);
    public void RecordJoin(string node) => _burst.RecordJoin(_frame, node);
    public void Record(string entry) => _burst.Record(entry);
    public void Fault(ActivityFault fault) => _burst.Fail(_frame, fault);
    public void Cancel(string childFrame) => _burst.Cancel(childFrame);
}
