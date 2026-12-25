using Models = Kernel.Model.Contracts;
using System.Text.Json.Nodes;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native;

/// <summary>The workflow a child start reaches, with its exact executable where the host knows one.</summary>
internal readonly record struct ChildWorkflowTarget(string Id, string? Definition = null, string? ExecutableSelection = null)
{
    /// <summary>The correlation id the child starts with; null leaves it without one.</summary>
    internal string? CorrelationId { get; init; }

    internal ChildSelection? Selection => ExecutableSelection is { } exact ? new(Id, Definition ?? Id, exact) : null;

    internal static ChildWorkflowTarget Of(Workflow workflow) => new(workflow.Id, workflow.Definition, workflow.ExecutableSelection);

    internal Models.WorkflowStart Start(string mode, JsonObject? input)
    {
        var start = NativeExecutionModel.Start(Id, mode, input, definition: Definition) with { ExecutableSelection = ExecutableSelection };
        return CorrelationId is null
            ? start
            : start with { Input = System.Text.Json.JsonSerializer.Serialize(new NativeStart(mode, input) { CorrelationId = CorrelationId }) };
    }
}

internal interface INativeTurn
{
    Contract.ActorRef Actor { get; }
    string Workflow { get; }
    bool HasExactIdentity { get; }
    bool IsAttachedChild => false;
    bool SavesWaitRecipes { get; }
    string OperationOrigin { get; }
    string? TestScopeId => null;
    /// <summary>The tenant the foundation admitted this instance under, when the turn has one (#6396).</summary>
    string? Tenant => null;
    /// <summary>Whether this turn commits recorded values: a published executable's run that keeps history.</summary>
    bool KeepsRecordedValues => false;
    ExactWorkflowStart? ExactStart => null;
    long Now { get; }
    /// <summary><see cref="Now"/>, plus the time that passed since this turn began.</summary>
    long StepTime { get; }
    NativeState State { get; set; }
    /// <summary>What this process keeps of the run until its next turn, and never stores.</summary>
    object? Memory { get; set; }
    object? Ambient { get; }
    IReadOnlyList<Contract.Message> Items { get; }
    IReceiptClock Clock { get; }
    string? TimerWait(Contract.Message message);
    bool TargetsCurrentLife(Contract.Message message);
    string? EventWait(Contract.Message message);
    Contract.ChildFinished ChildFinished(Contract.Message message);
    bool MayHaveRun();
    void Hold(Contract.Message message);
    void Reply(Contract.Message message, object? reply);
    string SendToSelf(string kind, object? payload = null, long? dueAt = null);
    WaitEntry StartChild(string frame, ChildWorkflowTarget workflow, string mode, JsonObject? input);
    Contract.ActorRef StartDetached(ChildWorkflowTarget workflow, string mode, JsonObject? input);
    void StartDetachedWork(DetachedRegisteredWorkRequest request) =>
        throw new NotSupportedException("The turn does not carry detached activity work.");
    void CancelChild(WaitEntry child);
    void StartJob(string key, BackgroundArgs arguments, TimeSpan? timeout, string? pool);
    void StartRegisteredWork(string key, RegisteredWorkRequest arguments, TimeSpan? timeout, string? pool) =>
        throw new NotSupportedException("The turn does not carry registered activity work.");
    void CancelJob(string key);
    void Subscribe(string key, string wait);
    void Unsubscribe(string key, string wait);
    void Recall(string id);
    void Publish(string key, string? payload, TimeSpan keep);
    void Emit(string channel, object? item);
    void Record(string entry);
    void RecordValue(Contract.ActorValueRecord value) { }
    void RecordFrameScheduled(string frame, int attempt) => Record($"a:{frame}:{attempt}");
    void RecordFrameStart(Frame frame) { }
    void RecordFrameOutcome(NativeJournalKind kind, Frame frame, IReadOnlyList<string>? outcomeNames = null) => Record($"{OutcomeCode(kind)}:{frame.Id}:{frame.Node}");
    /// <summary>An incident the frame's fault raised (#6727), open under ContinueWithIncidents and blocking under Fault.</summary>
    void RecordIncident(Frame frame, ActivityFault fault, bool open) => RecordFrameOutcome(NativeJournalKind.Incident, frame);
    /// <summary>A warning the frame's step raised (#6795). A turn without the structural journal keeps none.</summary>
    void RecordWarning(Frame frame, NativeWarning warning) { }
    internal static char OutcomeCode(NativeJournalKind kind) => kind switch
    {
        NativeJournalKind.Completed => 'c',
        NativeJournalKind.Faulted => 'f',
        NativeJournalKind.Cancelled => 'x',
        NativeJournalKind.Incident => 'i',
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
    void SetStatus(Contract.ActorStatus status, string? subStatus, JsonNode? output);
    void SetChildNoticeMetadata(string metadata) { }
    /// <summary>Replaces the output the run's own record keeps, without the values that must not be stored there.</summary>
    void RecordOutput(JsonNode output);
    /// <summary>One of the instance's own labels (Set Correlation Id, Set Instance Name); null removes it.</summary>
    void SetLabel(string name, string? value);
    bool TrySetCorrelationAndInstanceName(string? correlationId, string? instanceName) => false;
    bool TryReadInstanceName(out string? value)
    {
        value = null;
        return false;
    }
    string EffectKey(string node, string iteration, int attempt);
    void ExternalAttempt(string frame, string node, int attempt, bool mayHaveRun);
}

internal interface IReceiptClock
{
    string Terminal { get; }
    void Require();
    string Capture();
    long? Resolve(string reference);
    void Release(string reference);
    bool IsModelReference(string reference);
}
