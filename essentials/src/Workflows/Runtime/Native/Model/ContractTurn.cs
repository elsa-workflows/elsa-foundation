using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Contract = Kernel.Foundation.Contracts;
using Models = Kernel.Model.Contracts;

namespace Kernel.Native;

internal sealed class ContractTurn(Models.ITurn turn, long? endedAt = null,
    bool structuralJournal = false, TimeProvider? stepClock = null) : INativeTurn
{
    private readonly long _startedAt = stepClock?.GetTimestamp() ?? 0;
    private HashSet<string>? _timerHandles;

    public Contract.ActorRef Actor => turn.Instance.Ref;
    public string Workflow => turn.Instance.Workflow;
    public bool HasExactIdentity => true;
    public bool IsAttachedChild => turn.Instance.Parent is not null;
    public bool SavesWaitRecipes => true;
    public string OperationOrigin => Actor.Id;
    public string? TestScopeId => turn.Instance.TestScopeId;
    public string? Tenant => turn.Instance.Tenant;
    public bool KeepsRecordedValues => State.Mode != Modes.Ephemeral && turn.Instance.ExecutableSelection is not null;
    public ExactWorkflowStart? ExactStart =>
        turn.Instance is { Subject: { } subject, ExecutableSelection: { } selection } instance && instance.Tenant == subject.Tenant
            ? new(instance.Workflow, selection, subject.Tenant, subject.SubjectId)
            : null;
    public long Now => turn.Now;
    public long StepTime => stepClock is null ? Now : Now + (long)stepClock.GetElapsedTime(_startedAt).TotalMilliseconds;
    public NativeState State { get => (NativeState)turn.State; set => turn.State = value; }
    public object? Memory { get => turn.Memory; set => turn.Memory = value; }
    public object? Ambient => turn.Ambient;
    public IReadOnlyList<Contract.Message> Items => turn.Inbox;
    public IReceiptClock Clock { get; } = new ModelReceiptClock(turn.Now, endedAt);

    public bool TargetsCurrentLife(Contract.Message message) => true; // the foundation addressed this turn's exact ref
    public string? TimerWait(Contract.Message message)
    {
        // The foundation ties the sender to this life. Only an outstanding timer's exact handle can carry its payload.
        if (message.Sender != Actor) return null;
        _timerHandles ??= State.Waits.Values.Where(wait => wait.Kind == "timer" && wait.Key.Length > 0)
            .Select(wait => wait.Key).ToHashSet(StringComparer.Ordinal);
        if (!_timerHandles.Contains(message.Id)) return null;
        var receipt = JsonSerializer.Deserialize<TimerFired>(message.Payload!);
        return receipt is not null && State.Waits.TryGetValue(receipt.Wait, out var expected) &&
            expected.Kind == "timer" && expected.Key == message.Id ? receipt.Wait : null;
    }
    public string? EventWait(Contract.Message message) => message.Event?.Wait;
    public Contract.ChildFinished ChildFinished(Contract.Message message) => JsonSerializer.Deserialize<Contract.ChildFinished>(message.Payload!)!;
    public bool MayHaveRun() => false;
    public void Hold(Contract.Message message) => turn.Hold(message);
    public void Reply(Contract.Message message, object? reply) => turn.Reply(message, "response", reply);

    public string SendToSelf(string kind, object? payload = null, long? dueAt = null) =>
        turn.Send(Actor, kind, payload, dueAt);

    public WaitEntry StartChild(string frame, ChildWorkflowTarget workflow, string mode, JsonObject? input) =>
        new(frame, "child", turn.Start(workflow.Start(mode, input)).Id);

    public Contract.ActorRef StartDetached(ChildWorkflowTarget workflow, string mode, JsonObject? input) =>
        turn.Start(workflow.Start(mode, input), detached: true);

    public void StartDetachedWork(DetachedRegisteredWorkRequest request) =>
        turn.Start(DetachedRegisteredWork.Start(request), detached: true);

    public void CancelChild(WaitEntry child) => turn.Send(new Contract.ActorRef(child.Key), NativeKinds.Cancel);
    public void StartJob(string key, BackgroundArgs arguments, TimeSpan? timeout, string? pool) => turn.StartJob(key, arguments, timeout, pool);
    public void StartRegisteredWork(string key, RegisteredWorkRequest arguments, TimeSpan? timeout, string? pool) =>
        turn.StartJob(key, arguments, timeout, pool);
    public void CancelJob(string key) => turn.CancelJob(key);
    public void Subscribe(string key, string wait) => turn.Subscribe(key, wait);
    public void Unsubscribe(string key, string wait) => turn.Unsubscribe(key, wait);
    public void Recall(string id) => turn.Recall(id);
    public void Publish(string key, string? payload, TimeSpan keep) => turn.Publish(key, payload, keep);
    public void Emit(string channel, object? item) => turn.Emit(channel, item);
    public void Record(string entry) => turn.Record(entry);
    public void RecordValue(Contract.ActorValueRecord value) => turn.RecordValue(value);
    internal void RecordClock()
    {
        if (structuralJournal) turn.Record(NativeStructuralJournal.Create(NativeJournalKind.Turn, Now));
        else Record(FormattableString.Invariant($"t:{Now}"));
    }
    public void RecordFrameScheduled(string frame, int attempt)
    {
        if (structuralJournal) turn.Record(NativeStructuralJournal.Create(NativeJournalKind.Scheduled, StepTime, frame));
        else Record($"a:{frame}:{attempt}");
    }
    public void RecordFrameStart(Frame frame)
    {
        if (structuralJournal) turn.Record(NativeStructuralJournal.Create(NativeJournalKind.Started, StepTime, frame.Id, frame.Node, frame.Parent));
        else Record($"b:{frame.Id}:{frame.Node}:{frame.Parent}");
    }
    public void RecordFrameOutcome(NativeJournalKind kind, Frame frame, IReadOnlyList<string>? outcomeNames = null)
    {
        if (structuralJournal)
        {
            var entry = NativeStructuralJournal.Create(kind, StepTime, frame.Id, frame.Node, frame.Parent) with
                { StartedAt = frame.JobStartedAt, OutcomeNames = outcomeNames };
            if (kind == NativeJournalKind.Completed && frame.CommittedWorkflowState != NativeWorkflowStateChanges.None)
                entry = entry with { WorkflowStateReceipt = JsonSerializer.SerializeToElement(
                    new NativeWorkflowStateReceipt(frame.Attempt, frame.CommittedWorkflowState)) };
            turn.Record(entry);
        }
        else Record($"{INativeTurn.OutcomeCode(kind)}:{frame.Id}:{frame.Node}");
    }
    public void RecordIncident(Frame frame, ActivityFault fault, bool open)
    {
        State.ChildIncidents?.Record(frame.Id);
        if (structuralJournal)
            turn.Record(NativeStructuralJournal.Create(NativeJournalKind.Incident, StepTime, frame.Id, frame.Node, frame.Parent) with { Code = fault.Code, Message = fault.Message, Open = open });
        else Record($"{INativeTurn.OutcomeCode(NativeJournalKind.Incident)}:{frame.Id}:{frame.Node}");
    }
    public void RecordWarning(Frame frame, NativeWarning warning)
    {
        if (structuralJournal)
            turn.Record(NativeStructuralJournal.Create(NativeJournalKind.Warning, StepTime, frame.Id, frame.Node, frame.Parent) with
            {
                Code = warning.Code, Message = warning.Message, Severity = warning.Information ? "Information" : "Warning",
                Details = warning.Details is { Count: > 0 } details ? new SortedDictionary<string, string>(details.ToDictionary(), StringComparer.Ordinal) : null
            });
    }
    public void SetStatus(Contract.ActorStatus status, string? subStatus, JsonNode? output) => turn.SetStatus(status, subStatus, output);
    public void SetChildNoticeMetadata(string metadata) => turn.SetChildNoticeMetadata(metadata);
    public void RecordOutput(JsonNode output) => turn.RecordOutput(output);
    public void SetLabel(string name, string? value) => turn.SetLabel(name, value);
    public bool TrySetCorrelationAndInstanceName(string? correlationId, string? instanceName) =>
        turn.TrySetCorrelationAndInstanceName(correlationId, instanceName);
    public bool TryReadInstanceName(out string? value) => turn.TryReadInstanceName(out value);
    public string EffectKey(string node, string iteration, int attempt) => Models.EffectKey.For(Actor.Id, node, iteration, attempt);
    public void ExternalAttempt(string frame, string node, int attempt, bool mayHaveRun) { }
}

/// <summary>Receipt times owned by the model, with the foundation's end time supplied for retention checks.</summary>
internal sealed class ModelReceiptClock(long now, long? endedAt = null) : IReceiptClock
{
    private const string Prefix = "now:";
    public string Terminal => "workflow:end";
    public void Require() { }
    public string Capture() => Prefix + now.ToString(CultureInfo.InvariantCulture);
    public void Release(string reference) { }
    public bool IsModelReference(string reference) => reference.StartsWith(Prefix, StringComparison.Ordinal);

    public long? Resolve(string reference) => reference == Terminal ? endedAt :
        IsModelReference(reference) && long.TryParse(reference.AsSpan(Prefix.Length), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var value) ? value : null;
}
