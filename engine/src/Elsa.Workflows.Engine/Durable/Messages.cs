using System.Text.Json;
using Elsa.Actors.Addressing;
using Elsa.Workflows.Engine.Partitions;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>
/// Whether an actor still runs, and how it ended. Layer 3's meaning (a workflow's status), kept here because the row
/// carries it and the live output ends with it.
/// </summary>
public enum InstanceStatus { Running, Finished, Faulted, Cancelled }

/// <summary>What each commit of an instance leaves in the journal: the model's entries, only that its state changed, or nothing.</summary>
public enum History { Full, State, Minimal }

/// <summary>What a message needs to create its target when the target does not exist.</summary>
public sealed record CreationStart(long Generation, long Previous, string Intent);

/// <param name="Labels">The birth labels in the canonical text <see cref="StartLabels.Encode"/> writes, or null for none. A
/// label-free start serializes without the member, so its creation fingerprint is the one it had before labels existed.</param>
public sealed record StartSpec(string Model, string Definition, string? Input = null, string? Parent = null, bool Ephemeral = false, History History = History.Full,
    CreationStart? Creation = null, long ParentCreation = 0, TimeSpan? ShortWait = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Labels = null)
{
    /// <summary>A start with a key is refused while another root of the tenant with that key has not ended.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ExclusiveKey { get; init; }

    /// <summary>The durable root that a caller asks for, with its labels as <see cref="StartLabels"/> encoded them.</summary>
    internal static StartSpec ForRoot(Elsa.Actors.Core.StartSpec spec, string? labels) =>
        new(spec.Type, spec.TypeData, spec.Input, History: (History)spec.History, Labels: labels) { ExclusiveKey = spec.ExclusiveKey };

    internal string? FoundationInlineTenant { get; init; }
    // Set for a durable start whose first turn commits inline: the receipt key of the same operation on durable
    // admission, so a repeated operation is recognised whichever route its attempts take.
    internal string? InlineCommitOperation { get; init; }
    internal bool RequiresInlineCommit => InlineCommitOperation is not null;
}

internal sealed record SendOptions(TimeSpan? Delay = null, StartSpec? Start = null, long? TargetCreation = null, long? DueAt = null);

/// <summary>The storage key scopes an opaque wire ID without modifying it. Positive scopes identify
/// tickets by the exact split of the logical actor!key string, including when actor or key contains '!'.</summary>
public readonly record struct InboxKey(string Id, long Scope = 0, string? Match = null)
{
    internal const long ChildCreatorScope = long.MaxValue;
    internal const long EventDeliveryScope = -2;
    internal const long EventCreatorScope = -3;
    internal const long FoundationOccurrenceScope = -4;
    public bool HasIssuedOrigin => Scope == -1 || Scope > 0;
    public static InboxKey Issued(string id) => new(id, -1);
    public static InboxKey Custom(string actor, string id) => new(id, (long)int.MaxValue + 2 + actor.Length);
    public static InboxKey Ticket(string actor, string key, long creation = 0) => Ticket(actor, key, creation, 0);

    internal static InboxKey Ticket(string actor, string key, long creation, long generation)
    {
        if (generation < 0 || generation > 0 && creation <= 0) throw new ArgumentOutOfRangeException(nameof(generation));
        var id = Worker.TicketId(actor, key, creation);
        if (generation > 0) id += FormattableString.Invariant($"#g{generation}");
        return new(id, (long)CreationProtocol.Origin(actor, creation).Length + 1);
    }

    internal static InboxKey JobResult(string actor, string key, long creation, long generation = 0)
    {
        var ticket = Ticket(actor, key, creation, generation);
        return ticket with { Id = ticket.Id + "/result" };
    }
    public static implicit operator InboxKey(string ordinaryId) => new(ordinaryId);
    public override string ToString() => Id;
}

internal sealed record FoundationOperatorCommand(string? Selection)
{
    internal string? DeleteTarget { get; init; }
    internal FoundationTerminalStamp? QualifiedTerminal { get; init; }
    internal bool RootThenDelete { get; init; }
    internal bool RootHeldReply { get; init; }
    internal ParkRecoveryMode? RecoverMode { get; init; }
    internal string? FailedDeliveryProof { get; init; }
    internal IReadOnlyList<string>? RecoverHandles { get; init; }
    // A qualified root recover: the Park mark its selection sealed, the admission's ordinary window in milliseconds
    // for the rows it restores or clears, and the store's Park facts read when it was polled.
    internal FoundationParkMark? RootParkMark { get; init; }
    internal long? RootParkWindow { get; init; }
    internal FoundationRootParkFacts? RootParkFacts { get; init; }
    // S5b-2: the store's control that clears the next page of an open clearing.
    internal bool RootParkClear { get; init; }
}

internal sealed record FoundationTerminalStamp(long Revision, long At);

internal sealed record FoundationParkMark(long Revision, long At);

/// <summary>The message on which a workflow failed. <paramref name="Proof"/> is a digest of it.</summary>
internal sealed record FoundationFailedParkDelivery(string Id, long Scope, long Bytes, string Proof, string? EventKey, string? EventWait, string? EventId);

/// <summary>How many of the messages that a parked workflow keeps one commit can settle, and whether those are all of them.</summary>
internal readonly record struct FoundationParkPage(int Rows, long Bytes, bool Fits);

/// <summary>
/// What a workflow kept when an operator's command on its park was read. This holds while the workflow has <paramref name="Revision"/>.
/// <paramref name="Page"/> counts the messages that a recovery delivers again, or everything that the end of the workflow clears.
/// </summary>
internal sealed record FoundationRootParkFacts(FoundationParkMark? Mark, long Revision, FoundationParkPage Page)
{
    /// <summary>The messages that a recovery clears, because the workflow failed on them.</summary>
    internal int Consumed { get; init; }
    internal FoundationFailedParkDelivery? FailedInput { get; init; }
    internal bool RetryFitsPage { get; init; }
    internal bool RestoresFailedDelivery(FoundationOperatorCommand command) =>
        command.RecoverMode == ParkRecoveryMode.Retry && RetryFitsPage &&
        FailedInput is { } input && input.Proof == command.FailedDeliveryProof;

    internal Message? InlineRetry { get; init; }
    internal bool KeepsInlineRetry { get; init; }
    internal bool KeepsQueuedCreator { get; init; }
    /// <summary>The jobs that go on after a recovery.</summary>
    internal string? RemainingJobs { get; init; }
    /// <summary>The timers that are still there after a recovery. Null when they are too many to recover.</summary>
    internal IReadOnlyList<Message>? Timers { get; init; }

    /// <summary>The workflow has jobs, children, custom handles or waits that its end cannot settle.</summary>
    internal bool Outstanding { get; init; }
    /// <summary>A message other than one from outside is pending, so the workflow cannot be deleted yet.</summary>
    internal bool Residue { get; init; }
    /// <summary>The command that is clearing what the workflow keeps, page by page, and how much it has cleared.</summary>
    internal string? Clearing { get; init; }
    internal long Cleared { get; init; }

    internal const int MaxProtectionRefusals = 5;
    internal long ProtectionRefusals { get; init; }

    internal bool StopsForUnreadableProtection => ProtectionRefusals >= MaxProtectionRefusals - 1;
    internal static string ProtectionRefusal(string operation) => Json.Write(new { Outcome = "refused", Operation = operation, Reason = "unavailable" });
    internal static string ProtectionStopped(string operation, long cleared) =>
        Json.Write(new { Outcome = "clearing-stopped", Operation = operation, Reason = "unavailable", Cleared = cleared });
}

/// <summary>A message. Times are database time in milliseconds.</summary>
public sealed record Message(
    string Id, InstanceRef Target, string Kind, string? Payload = null, string? Sender = null,
    StartSpec? Start = null, long? Due = null, long? KeepUntil = null, string? ReplyTo = null, long? TargetCreation = null, long SenderCreation = 0)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public long InboxScope { get; private init; }
    // Qualified identity returned with a generated creator by its PostgreSQL poll. Never accepted from external ingress.
    internal (string Actor, string Tenant, string Reference)? FoundationRootBinding { get; init; }
    internal bool BindFoundationChild { get; init; }
    internal bool FoundationRootChildNotice { get; init; }
    internal bool FoundationRootChildInput { get; init; }
    internal (string Tenant, string ActorType)? FoundationScheduleControl { get; init; }
    internal bool StoreStartInputOnce { get; init; }
    internal Message? StoredEnvelope { get; init; }
    internal EventMatch? ProjectedEvent { get; init; }
    internal string? EventStartAmbientKey { get; init; }
    internal FoundationOperatorCommand? Operator { get; init; }
    internal ParkCatchUpTicket? ParkCatchUp { get; init; }
    internal FoundationPublishWork? FoundationPublish { get; init; }
    internal bool HasFencedEventStep => ParkCatchUp is not null || FoundationPublish is not null;
    internal bool IsControl => Operator is not null || Kinds.IsControl(Kind) || Kind is Kinds.Drain or Kinds.ParkExpiry or Kinds.Cascade;
    internal bool ActorAuthored { get; init; }
    internal bool CascadeOrigin { get; private init; }
    internal bool FoundationJobResult { get; init; }
    internal long JobGeneration { get; init; }
    internal bool FoundationHeldJobResult { get; init; }
    private WeakReference<Message>? _issuedTicket;
    internal bool HasIssuedTicket => _issuedTicket?.TryGetTarget(out var issued) == true && ReferenceEquals(issued, this);
    internal Message WithoutTicketAuthority() => this with { _issuedTicket = null };

    internal Message AsEngineTicket()
    {
        // Authority belongs to the final emitted envelope. A record copy cannot carry it to another message.
        _issuedTicket = new(this);
        return this;
    }
    internal Message AsCascadeTerminate() => (this with { CascadeOrigin = true }).AsEngineTicket();
    internal Message WithoutCascadeOrigin() => CascadeOrigin ? this with { CascadeOrigin = false } : this;
    internal long DeliveryOrder(long seq) => FoundationHeldJobResult ? -seq : seq;
    internal bool ActorControl => ActorAuthored && Kind.StartsWith("engine.", StringComparison.Ordinal);
    [System.Text.Json.Serialization.JsonIgnore]
    public string? EventMatch { get; private init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public InboxKey InboxKey => new(StorageId ?? Id, InboxScope, EventMatch);
    internal string? StorageId { get; init; }
    public Message WithInboxScope(long scope, string? match = null) => this with { InboxScope = scope, EventMatch = match };
    public Message AsIssued() => WithInboxScope(InboxKey.Issued(Id).Scope);
    public Message AsOrdinary() => InboxScope == 0 && EventMatch is null && !CascadeOrigin ? this :
        this with { InboxScope = 0, EventMatch = null, CascadeOrigin = false };
    // Creation provenance is assigned by the accepted event insert or StartChild. Outside entry points
    // discard their supplied scope. Ordinary application sends can address an already running child.
    internal bool SuppliedCreator => Start is not null &&
        (Target.ChildAddress && InboxScope != InboxKey.ChildCreatorScope &&
            !(BindFoundationChild && FoundationRootBinding is not null) ||
         Target.EventStartAddress && (EventMatch is null || InboxScope > -2));
    public T Read<T>() => Json.Read<T>(Payload!);
}

public sealed record JobFinished([property: System.Text.Json.Serialization.JsonConverter(typeof(DurableKeyJson))] string Key, string? Result, string? Error);

public static class Kinds
{
    internal const string ChildFinished = "child-finished";
    public const string Start = "start";
    public const string JobFinished = "job-finished";
    public const string Event = "event";
    internal const string JobDeadline = "engine.job-deadline";
    internal const string Drain = "engine.drain";
    internal const string Cascade = "engine.cascade";
    internal const string ParkExpiry = "engine.park-expiry";
    public const string Job = "engine.job";    // a job's ticket: the intent while the work is in flight, the result afterwards
    public const string Meet = "engine.meet";  // "read the events for the keys this commit subscribed"

    // What anyone may tell the engine to do with an instance. The actor type handles them alone, in order; no model sees
    // them. Delivery treats them apart (they pass a withheld actor, go alone, are never suspects), so they are named here.
    public const string Suspend = "engine.suspend";     // deliver nothing but engine messages until a resume
    public const string Resume = "engine.resume";
    public const string Terminate = "engine.terminate";   // end it, its jobs and its waits, and every instance it started
    public const string Delete = "engine.delete";         // remove an ended instance: its row, its waits, its journal rows
    internal const string Recover = "engine.recover";     // resolve a Park; not a control, so a parked actor's turn order applies

    public static void RequireApplicationSend(string kind)
    {
        if (IsPrivateEngineKind(kind))
            throw new ArgumentException("The foundation reserves this message kind.", nameof(kind));
    }

    internal static bool IsPrivateEngineKind(string kind) => kind.StartsWith("engine.", StringComparison.Ordinal) &&
        !IsControl(kind) && kind is not ("engine.recover" or "engine.discard" or "engine.migrate");

    internal const string UnissuedPrivateKind = "The outcome includes a private engine kind with no issuer.";
    internal static bool IsUnissuedPrivate(Message message) => IsPrivateEngineKind(message.Kind) && !message.HasIssuedTicket;

    public static bool IsControl(string kind) => kind is Suspend or Resume or Terminate or Delete;
    public const string Publish = "engine.publish";    // NATIVE N1: "publish this event now that the commit has landed"
}

/// <summary>A background job: it may execute more than once; its result changes state once.</summary>
internal interface IJob
{
    InstanceRef Instance { get; }
    long Creation => 0;
    string? AttemptId => null;
    int AttemptNumber => 1;
    int FailedAttempts => 0;
    long? Deadline => null;
    string Key { get; }
    string? Arguments { get; }
}

public static class Json
{
    public static string Write(object? value) => JsonSerializer.Serialize(value, value?.GetType() ?? typeof(object));
    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json)!;
    public static object Read(string json, Type type) => JsonSerializer.Deserialize(json, type)!;
}
