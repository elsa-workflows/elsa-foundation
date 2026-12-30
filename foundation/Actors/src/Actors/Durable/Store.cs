using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using Elsa.Actors.Addressing;
using Elsa.Actors.Ownership;
using Elsa.Actors.Storage;

namespace Elsa.Actors.Durable;

/// <summary>
/// An actor's row. The durable layer's part: <c>Revision</c>, <c>State</c> (opaque), <c>StateVersion</c>, <c>History</c> and
/// <c>Jobs</c>, the keys of the background jobs in flight. The workflow instance's part (layer 3): <c>Model</c>,
/// <c>Definition</c>, <c>Status</c>, <c>Parent</c>, <c>Fault</c>, <c>Suspended</c> and <c>Children</c>, the instances it started
/// that have not finished. One row, so one write per commit. JSON arrays or null.
/// <c>PendingStart</c> is the durable owner's initial delivery ID only while its first authored work remains held.
/// </summary>
[Experimental("ELSAEXP001")]
public sealed record InstanceRow(string Id, string Model, string Definition, InstanceStatus Status, string State, long Revision, string? Parent, string? Fault = null, string? Jobs = null, History History = History.Full, bool Suspended = false, string? Children = null, int StateVersion = 1, string? CommitTimes = null,
    long Creation = 0, bool Retired = false, string? StartIntent = null, long ParentCreation = 0, InboxKey? PendingStart = null, string? CustomHandles = null, bool IdentityOnly = false, bool IdentityMetadataRequired = false)
{
    // Header travelling with an ordinary qualified root in its owner. Providers reload their persisted image on takeover.
    internal FoundationDispatchHeader? FoundationDispatchHeader { get; init; }
    internal bool FoundationNullState { get; init; }
    internal InstanceRow WithFoundationState(string? value) => this with { State = value ?? "null", FoundationNullState = value is null };

    internal long? NextJobGeneration { get; init; }
    internal (string Tenant, InboxKey Creator)? FoundationInlineBirth { get; init; }
    internal FoundationHeaderChange? FoundationInlineHeader { get; init; }
    internal long ParkResolutionGeneration { get; init; }
    internal ParkDiscardDrain? ParkDiscard { get; init; }
    internal ParkRecoveryDrain? ParkRecovery { get; init; }
    internal string? ParkTimerDispositions { get; init; }
    internal string? ParkRestartedJobs { get; init; }
    internal ParkRelease? ParkCohort { get; init; }
    internal bool EndedDuringParkRecovery { get; init; }
    internal bool ParkDiscarded { get; init; }
    internal CascadeDischarge? Cascade { get; init; }
    internal CascadeRegistry? HeldCascade { get; init; }
    internal bool HasCascadeObligation => Cascade is not null || HeldCascade is not null;

    internal InstanceRow WithoutInlineBirth() => FoundationInlineBirth is null
        ? this : this with { FoundationInlineBirth = null, FoundationInlineHeader = null };
}

/// <summary>An id that was asked for and the row the store has under exactly that id, or null when it has none.</summary>
[Experimental("ELSAEXP001")]
public sealed record ActorLookup(string Id, InstanceRow? Row)
{
    /// <summary>One lookup per id, in the order of <paramref name="ids"/>, matched with <paramref name="rows"/> by exact id.</summary>
    public static IReadOnlyList<ActorLookup> Ordinal(IReadOnlyCollection<string> ids, IReadOnlyList<InstanceRow> rows)
    {
        var found = rows.ToDictionary(row => row.Id, StringComparer.Ordinal);
        return ids.Select(id => new ActorLookup(id, found.GetValueOrDefault(id))).ToList();
    }
}

/// <summary>A message row as a poll returns it.</summary>
[Experimental("ELSAEXP001")]
public sealed record Stored(Message Message, long Seq, long Seen, int Attempts, long Trial)
{
    internal bool PersistedHold { get; init; }
    internal ParkRelease? ReleasedBy { get; init; }
    internal int PayloadLength { get; init; }
    internal string? ReplyTenant { get; init; }
}

/// <summary>A start that its owner took in memory, and how long the owner may still commit it.</summary>
internal sealed record InMemoryStart(Message Creator, Func<TimeSpan> LeaseRemaining);

/// <summary>What an actor that was started in memory keeps when it fails.</summary>
/// <param name="Before">The actor as its last turn left it. Null when it failed on its start.</param>
/// <param name="Inputs">The messages on which it failed and the ones that waited, in the order in which they arrived.</param>
internal sealed record InMemoryPark(InstanceRow? Before, IReadOnlyList<InMemoryParkInput> Inputs);
internal sealed record InMemoryParkInput(Message Envelope, bool Failed);

/// <summary>A wait of an instance; or, with <c>Start</c> and no instance, a definition that starts an instance for every event of the key.</summary>
[Experimental("ELSAEXP001")]
public sealed record SubscriptionRow(
    [property: JsonConverter(typeof(DurableKeyJson))] string Key,
    [property: JsonConverter(typeof(DurableKeyJson))] string Instance,
    [property: JsonConverter(typeof(DurableKeyJson))] string Wait, StartSpec? Start = null, long Creation = 0)
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? Tenant { get; init; }
    internal bool FoundationKeepsEvents { get; init; }
    internal Guid? FoundationIncarnation { get; init; }
    internal long? FoundationRegisteredAt { get; init; }
}

[Experimental("ELSAEXP001")]
public sealed record EventRow(
    [property: JsonConverter(typeof(DurableKeyJson))] string Key,
    [property: JsonConverter(typeof(DurableKeyJson))] string Id, string? Payload, long KeepUntil)
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? Tenant { get; init; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal long FoundationOccurrence { get; init; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal Guid? FoundationIncarnation { get; init; }

    internal InboxKey? FoundationPublishTicket { get; init; }
    internal long? FoundationAcceptedAt { get; init; }
    internal bool FoundationPublishFailed { get; init; }
}

[Experimental("ELSAEXP001")]
public sealed record JournalRow(int Partition, long Position, string Instance, long Revision, string Entries)
{
    internal long FoundationCreation { get; init; }
}

[Experimental("ELSAEXP001")]
public sealed record Polled(IReadOnlyList<Stored> Messages, long Now);

// An optional owner read can project bounded lookups with the inbox page. A null
// projection leaves the regular load path responsible for resolving the actual requests.
internal interface IOwnerPollLookups
{
    const int MaximumActors = 8;
    bool CanPollLookups { get; }
    ValueTask<(Polled Poll, IReadOnlyList<ActorLookup>? Lookups)> PollLookupsAsync(IReadOnlyCollection<PartitionFence> fences,
        TimeSpan horizon, int limit, Func<Polled, string[]> selectLookups, CancellationToken cancellationToken);
}

internal enum ParkKeepReason { Consumed, Arrived, Selected }

/// <summary>
/// One instance's part of a commit. <c>Expected</c> is the revision the row must have; null means the row is new.
/// <c>Consumed</c> messages are deleted; <c>Done</c> ones (outside commands, which carry keep_until) are marked done.
/// <c>Held</c> messages stay, and are no longer on trial: their turn ran and did not kill the process.
/// <c>Delete</c> requires a present <c>Expected</c> matching an existing row. With <c>Row</c> null it is a trusted
/// raw deletion; otherwise <c>Row</c> must be the canonical retirement marker with a non-null deletion journal. Both remove positive journal history;
/// the delete's own journal item records removal. Missing actors never acquire a default revision.
/// <c>Unsubscribe</c> deletes every subscription of the instance: it was ended by force and the engine holds no list of them.
/// <c>Subscribed</c> and <c>Unsubscribed</c> are idempotent: a wait that is there already stays one wait,
/// and removing one that is not there changes nothing; neither is a count that does not match. Within a turn its
/// subscribes apply before its unsubscribes.
/// </summary>
[Experimental("ELSAEXP001")]
public sealed record TurnCommit(
    string Instance, InstanceRow? Row, long? Expected, IReadOnlyList<InboxKey> Consumed, IReadOnlyList<InboxKey> Done, IReadOnlyList<Message> Sent,
    IReadOnlyList<SubscriptionRow> Subscribed, IReadOnlyList<SubscriptionRow> Unsubscribed, string? Journal, bool Unsubscribe = false, IReadOnlyList<InboxKey>? Held = null, bool Delete = false)
{
    /// <summary>
    /// What kind of turn this is, with what only that kind writes. <c>TurnCommitBuilder</c> sets it on every commit that reaches a
    /// database store, and that store refuses a worker's commit without one. The in-memory store does not read it.
    /// </summary>
    internal TurnCommand? Command { get; init; }

    internal FoundationHeaderChange? Header { get; init; }
    internal IReadOnlySet<InboxKey>? FoundationSelfRecalls { get; init; }
    internal HashSet<InboxKey>? FoundationHeldPromotions { get; init; }
    internal IReadOnlyList<InboxKey>? FoundationReleasedHolds { get; init; }
    internal bool OpensPark { get; init; }
    internal IReadOnlyDictionary<InboxKey, ParkKeepReason>? FoundationKept { get; init; }
    internal ParkPageClear? FoundationParkClear { get; init; }
    internal ParkRecoveryPage? FoundationRecoveryPage { get; init; }
    internal ParkRetryOpen? FoundationRetry { get; init; }
    internal ParkTimerOpen? FoundationRecoveryTimers { get; init; }
    internal ParkJobOpen? FoundationRecoveryJobs { get; init; }
    internal IReadOnlyList<ParkSubscriptionRecipe>? FoundationRecoverySubscriptions { get; init; }
    internal InboxKey? FoundationCatchUpStep { get; init; }
    internal long? FoundationCatchUpBefore { get; init; }
    internal int? FoundationCatchUpExpected { get; init; }
    internal ParkCatchUpFailure? FoundationCatchUpFailed { get; init; }
    internal long? FoundationPublicationSequence { get; init; }
    internal CascadeCommit? FoundationCascade { get; init; }
    internal IReadOnlyList<Message>? FoundationRootChildSends { get; init; }
    internal IReadOnlyList<Message>? FoundationRootPublications { get; init; }
    internal TurnContributions? Contributions { get; init; }
    internal RetainedRootResponse? FoundationRetainedResponse { get; init; }
}

internal sealed record RetainedRootResponse(string Key, long CapturedAt, bool Present, byte[]? Payload);

internal sealed record FoundationDispatchHeader(string Tenant, string Reference, FoundationHeaderChange Header, long TerminalGrowth = 0)
{
    internal FoundationTerminalStamp? Terminal { get; init; }
    internal bool RefreshTerminal { get; init; }
}

internal sealed record FoundationHeaderChange(string TypeData, IReadOnlyDictionary<string, string> Labels);

/// <summary>What the owner of <c>Partition</c> at <c>Epoch</c>, believing the position is <c>Position</c>, writes in one transaction.</summary>
[Experimental("ELSAEXP001")]
public sealed record CommitBatch(
    int Partition, long Epoch, long Position, TimeSpan Lease, bool HandOver, IReadOnlyList<TurnCommit> Turns,
    IReadOnlyList<InboxKey> Seen, IReadOnlyList<InboxKey> Trial)
{
    /// <summary>Counted clears of pending job trials at this batch's exact fence epochs.</summary>
    public IReadOnlyList<InboxKey> ClearJobTrials { get; init; } = [];

    /// <summary>
    /// The latest due time of a send the owner hands over in memory. A send due later is written unseen even under
    /// <c>HandOver</c>: the owner's poll reads it once it comes within the poll's horizon, so an actor waiting on a long
    /// timer is not kept in memory until then. <see cref="long.MaxValue"/> hands over every send.
    /// </summary>
    public long HandOverDue { get; init; } = long.MaxValue;

    /// <summary>
    /// Whether the store writes this send seen at its partition's epoch, when the batch fences that partition: the owner
    /// holds it in memory. A merged batch keeps the smallest <see cref="HandOverDue"/> of its parts, so a row written seen
    /// is always one its owner holds. The reverse need not hold: a send due between two parts' bounds is written unseen
    /// while its owner holds it, so the poll offers it again until it is consumed, and the owner skips it as held.
    /// </summary>
    public bool HandsOver(Message message) => HandOver && (message.Due ?? 0) <= HandOverDue;

    internal PublicationAttempt? PublicationReservation { get; init; }

    /// <summary>Optional due-depth estimates written under the exact fences of this batch.</summary>
    internal IReadOnlyDictionary<int, int>? DueBacklog { get; init; }

    /// <summary>
    /// How far the position moves: one per journal row. It counts the whole batch, while <c>Position</c> is the lowest
    /// fenced partition's; in the owned-set form each partition moves by <see cref="PositionsIn"/>.
    /// </summary>
    public int Positions => Turns.Count(s => s.Journal is not null);

    internal CommitBatch WithoutActorJournals(IReadOnlySet<string>? refused) => refused is { Count: > 0 }
        ? this with
        {
            Turns = [.. Turns.Select(turn => refused.Contains(turn.Instance) ? turn with { Journal = null } : turn)]
        }
        : this;

    /// <summary>
    /// The owned-set form (<see cref="Owned"/>): every virtual partition the batch touches, each at its own epoch and
    /// position. The batch lands only if every one of these fences matches; one stale fence rolls the whole batch back.
    /// Null in the one-partition form, which fences <c>(Partition, Epoch, Position)</c>; in the owned-set form those three
    /// name the lowest fenced partition, so a store that fences one partition per commit reads a one-element set as today.
    /// </summary>
    public IReadOnlyList<PartitionFence>? Fences { get; init; }

    /// <summary>The fences this batch checks, in ascending partition id: the order a store locks their rows in.</summary>
    public IReadOnlyList<PartitionFence> Fenced => Fences is { } fences ? [.. fences.OrderBy(f => f.Partition)] : [new(Partition, Epoch, Position)];

    /// <summary>
    /// The partition whose journal and position a turn moves: in the one-partition form the batch's partition (as today),
    /// and in the owned-set form, one fence or several, the virtual partition the turn's address embeds; -1 when it embeds none.
    /// </summary>
    public int PartitionOf(TurnCommit turn) => Fences is null ? Partition : StoreBatchRules.AddressPartition(turn.Instance) ?? -1;

    /// <summary>How far this batch moves one partition's position.</summary>
    public int PositionsIn(int partition) => Turns.Count(t => t.Journal is not null && PartitionOf(t) == partition);

    /// <summary>A batch fenced by an owned set. A one-element set is the one-partition batch of today, with <see cref="Fences"/> set.</summary>
    public static CommitBatch Owned(IReadOnlyList<PartitionFence> fences, TimeSpan lease, bool handOver, IReadOnlyList<TurnCommit> turns,
        IReadOnlyList<InboxKey> seen, IReadOnlyList<InboxKey> trial)
    {
        var lowest = fences.MinBy(f => f.Partition) ?? throw new ArgumentException("An owned batch fences at least one partition.", nameof(fences));
        return new(lowest.Partition, lowest.Epoch, lowest.Position, lease, handOver, turns, seen, trial) { Fences = fences };
    }
}

/// <summary>
/// <c>Landed</c> is false when the fence matched nothing. <c>Seqs</c> are those of the inserted messages, in the order of
/// the batch's turns and of each turn's <c>Sent</c>.
/// </summary>
[Experimental("ELSAEXP001")]
public sealed record Committed(bool Landed, long Now, IReadOnlyList<long> Seqs)
{
    // Timers minted by the commit clock rather than supplied in TurnCommit.Sent.
    internal IReadOnlyList<Stored> ParkExpiries { get; init; } = [];
    internal IReadOnlyList<RetiredReply> RetiredReplies { get; init; } = [];
    // Partitions whose inbox the commit wrote beside the messages in TurnCommit.Sent: the deliveries of an event.
    internal IReadOnlyCollection<int> InboxWrites { get; init; } = [];
    internal IReadOnlyDictionary<string, InlineRootResult>? InlineRefusals { get; init; }
    internal IReadOnlyDictionary<string, IReadOnlyList<InboxKey>>? CascadeRemovals { get; init; }
}

/// <summary>
/// A store's refusal of a batch it cannot persist as the owner submitted it. None of the batch landed and its fences held.
/// The owner first resets and rereads, since its memory can be behind the store. A turn refused again after that is definite:
/// a flush commits the batch's actors one by one and parks the one refused. It stays a <see cref="NotSupportedException"/>
/// for a caller that commits directly.
/// </summary>
internal sealed class StoreShapeRefusal(string message, Exception? inner = null) : NotSupportedException(message, inner);

// Optional local scheduling data. These observations never issue a database call.
internal interface IFoundationSchedulingStore
{
    string? FoundationScheduleTenant(CreationAddress address);
    ParkDrainSample? SampleParkDrains(string node, IReadOnlyList<PartitionFence> owned, Func<InboxKey, bool> handedOffHere);
}

internal readonly record struct DueBacklogRead(int Partition, bool ReadPublished);
internal sealed record DueBacklogSample(int Partition, int? Published, int Estimate);

internal interface IDueBacklogStore
{
    bool MeasuresDueBacklog => true;
    ValueTask<int> ReadPublishedDueBacklogAsync(int partition, CancellationToken cancellationToken);

    // Count pending due rows using the store's clock, stopping at a positive cap.
    ValueTask<int> CountDueBacklogAsync(int partition, int cap, CancellationToken cancellationToken = default);

    async ValueTask<IReadOnlyList<DueBacklogSample>> SampleDueBacklogAsync(IReadOnlyList<DueBacklogRead> reads, int cap,
        CancellationToken cancellationToken)
    {
        var samples = new List<DueBacklogSample>(reads.Count);
        foreach (var read in reads)
        {
            if (cancellationToken.IsCancellationRequested) break;
            try
            {
                int? published = read.ReadPublished ? await ReadPublishedDueBacklogAsync(read.Partition, cancellationToken) : null;
                samples.Add(new(read.Partition, published, await CountDueBacklogAsync(read.Partition, cap, cancellationToken)));
            }
            catch (Exception)
            {
                // Observations are independent. Leave the last estimate in place until the next interval.
            }
        }
        return samples;
    }
}

/// <summary>
/// The durable layer's storage contract, stated by what each operation guarantees. It also keeps the built-in runtime's
/// membership (<see cref="IMembership"/>): the node rows and which partitions nobody holds.
/// </summary>
/// <remarks>
/// Experimental in Elsa 4.0: the storage contract may change in a minor release. A commit may write to several partitions
/// at once, which a store that spreads partitions over several databases cannot keep.
/// <para>
/// A store compares actor ids exactly, code unit by code unit: two ids that differ in case or in an accent name two
/// actors, and a read by one never returns the row of the other. A store on a database gives its id columns a binary
/// collation for that. The engine keeps what it has in memory under the id as written and has no notion of two
/// spellings of one id; the conformance suite checks the rule ("actor addressing"). The one difference a store may
/// ignore is a space at the end of an id: SQL Server ignores it under every collation, which is why the engine refuses
/// a name that ends in one (<see cref="FoundationMetadataLimits.FitsName"/>). This is about actor ids; event and
/// correlation keys are matched by the store itself (<see cref="PublishedMatchesAsync"/>).
/// </para>
/// </remarks>
[Experimental("ELSAEXP001")]
public interface IWorkerStore : IActorOwnershipStore
{
    /// <summary>The shared Unix-millisecond source, when the built-in foundation can read it locally.</summary>
    Func<long>? FoundationClock { get; }

    bool SupportsCascadePages => false;

    /// <summary>Qualified creation headers, retired high-water marks and exact target envelopes; default unavailable.</summary>
    bool CreationIdentityAvailable => false;
    /// <summary>Irreversible empty markers for generated physical addresses, independent of positive generations.</summary>
    bool PhysicalRetirementAvailable => false;

    /// <summary>
    /// Qualified immutable clock facts in the same atomic commit; unavailable by default. A qualified store returns
    /// the exact authoritative stamp time in Committed.Now; the generic permission to omit that time does not apply.
    /// </summary>
    bool CommitClockAvailable => false;

    /// <summary>
    /// The fenced commit. Throws <see cref="StoreException"/>; anything else thrown counts as an unknown outcome. A batch
    /// over several virtual partitions (<see cref="CommitBatch.Fences"/>) needs <see cref="OwnedSetsAvailable"/>: it
    /// locks the fence rows in ascending partition id, and lands only if every fence matches. Its Seen and Trial marks
    /// record the epoch of each message's own virtual partition, which must be fenced. A store that fences one partition
    /// (it calls <see cref="StoreBatchRules.Validate"/> without <c>ownedSets</c>) refuses such a batch as definite.
    /// </summary>
    ValueTask<Committed> CommitAsync(CommitBatch batch, CancellationToken cancellationToken = default);

    /// <summary>A plain read: rows of the partition not yet seen at this epoch, not done, due within the horizon, in seq order.</summary>
    ValueTask<Polled> PollAsync(int partition, long epoch, TimeSpan horizon, int limit, CancellationToken cancellationToken = default);

    /// <summary>The store commits a batch over several virtual partitions all or nothing under their k fence rows. Default unavailable.</summary>
    bool OwnedSetsAvailable => false;

    /// <summary>Whether the store applies <see cref="CommitBatch.ClearJobTrials"/> under the batch's fences.</summary>
    bool SupportsJobTrialClear => false;

    /// <summary>
    /// One poll of an owned set: each partition's rows not yet seen at that partition's epoch, merged in seq order, at most
    /// <paramref name="limit"/>. Rows of different partitions are ordered only to the store's tick: two added in one tick
    /// may come in either order (Mongo's sequence is each partition's clock, in milliseconds).
    /// </summary>
    async ValueTask<Polled> PollAsync(IReadOnlyCollection<PartitionFence> owned, TimeSpan horizon, int limit, CancellationToken cancellationToken = default)
    {
        StoreBatchRules.RequireDistinct(owned);
        var (rows, now) = (new List<Stored>(), long.MaxValue);
        foreach (var fence in owned.OrderBy(f => f.Partition))
        {
            var one = await PollAsync(fence.Partition, fence.Epoch, horizon, limit, cancellationToken);
            now = Math.Min(now, one.Now);
            rows.AddRange(one.Messages);
        }
        return new([.. rows.OrderBy(m => m.Seq).Take(limit)], owned.Count == 0 ? 0 : now);
    }

    /// <summary>Add a message. False when the id exists already.</summary>
    ValueTask<bool> AddAsync(Message message, CancellationToken cancellationToken = default);

    /// <summary>Insert the delivery derived from an event and subscription. Repeating the match is idempotent.</summary>
    ValueTask<EventAcceptance> AddEventAsync(EventDelivery delivery, CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<InstanceRow>> LoadAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default);

    /// <summary>
    /// <see cref="LoadAsync"/> with one answer per id, in the order asked, so that a missing row is an answer too.
    /// </summary>
    async ValueTask<IReadOnlyList<ActorLookup>> LoadActorsAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default) =>
        ActorLookup.Ordinal(ids, await LoadAsync(ids, cancellationToken));

    ValueTask PublishAsync(EventRow @event, CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<SubscriptionRow>> FindSubscriptionsAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Register a subscription of kind start. Waits of instances are written by their commits, not here. Idempotent.</summary>
    ValueTask SubscribeAsync(SubscriptionRow subscription, CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<EventRow>> FindEventsAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default);

    /// <summary>Read canonical persisted rows using this store's correlation and identity equality.</summary>
    ValueTask<IReadOnlyList<EventRoute>> PublishedMatchesAsync(EventRow published, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<EventRoute>> KeptMatchesAsync(IReadOnlyList<SubscriptionRow> waits, CancellationToken cancellationToken = default);

    ValueTask<IReadOnlyList<JournalRow>> ReadJournalAsync(int partition, long after, int take, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a batch of the rows whose window has passed: handled outside commands, events, and the receipts of starts,
    /// sends and operator commands. Returns how many it deleted: <see cref="ExpiredRowSweep.Batch"/> or more when there may be others.
    /// </summary>
    ValueTask<int> SweepAsync(CancellationToken cancellationToken = default);
}

/// <summary>A read-only event delivery. Only the event router constructs this envelope.</summary>
[Experimental("ELSAEXP001")]
public sealed class EventDelivery
{
    internal EventDelivery(Message message, string match, string? foundationTenant = null)
    {
        Message = message.WithInboxScope(InboxKey.EventDeliveryScope, match);
        Tenant = foundationTenant;
    }

    internal string? Tenant { get; }
    public Message Message { get; }
    public Message At(string unique) => Message.Start is null ? Message : Message with { Target = InstanceRef.ForEvent(Message.Target.Partition, unique) };
}

[Experimental("ELSAEXP001")]
public sealed record EventRoute(EventRow Event, SubscriptionRow Wait)
{
    internal StringComparer? FoundationKeyEquality { get; init; }
    private (EventRow Event, SubscriptionRow Wait)? StoreJoin { get; init; }

    // A relational join compares these particular stored rows under the database collation.
    // The ordinary constructor and Foundation routes retain their own key comparison.
    internal static EventRoute FromLegacyStoreJoin(EventRow publication, SubscriptionRow registration)
    {
        if (publication.Key == registration.Key || publication.Tenant is not null ||
            registration.Tenant is not null || CreationProtocol.Qualified(registration))
            return new(publication, registration);
        return new(publication, registration) { StoreJoin = (publication, registration) };
    }

    public EventDelivery Delivery(int partitions = 1, string? replyTo = null)
        => Delivery(partitions, replyTo, null);

    internal EventDelivery Delivery(int partitions, string? replyTo, InboxKey? scopedKey)
    {
        var storedPair = StoreJoin is { } joined && ReferenceEquals(Event, joined.Event) && ReferenceEquals(Wait, joined.Wait);
        if (Event.Tenant != Wait.Tenant ||
            !storedPair && !(FoundationKeyEquality ?? StringComparer.Ordinal).Equals(Event.Key, Wait.Key))
            throw new ArgumentException("The event and wait must share their key and tenant scope.");
        var delivery = EventRouting.Deliver(Event, Wait, partitions) with { ReplyTo = replyTo };
        if (Event is { Tenant: not null, FoundationIncarnation: { } incarnation })
        {
            var key = scopedKey ?? new InboxKey(FoundationEventIdentity.DeliveryId(Event, Wait, incarnation),
                InboxKey.EventDeliveryScope, FoundationEventIdentity.Match(Event, incarnation));
            delivery = delivery with
            {
                Id = key.Id,
                Payload = FoundationEventDelivery.Encode(Event, Wait, incarnation)
            };
            return new(delivery, key.Match!, Wait.Tenant);
        }
        var match = new EventMatch(Wait.Key, Event.Id, Wait.Instance, Wait.Wait, Wait.Creation)
        {
            Tenant = Wait.Tenant,
            FoundationOccurrence = Event.FoundationOccurrence
        };
        return new(delivery, match.Encode(), Wait.Tenant);
    }
}

[Experimental("ELSAEXP001")]
public sealed record EventAcceptance(bool Added, InstanceRef Target)
{
    public static implicit operator bool(EventAcceptance result) => result.Added;
}

[Experimental("ELSAEXP001")]
public sealed record EventMatch(
    [property: JsonConverter(typeof(DurableKeyJson))] string Key,
    [property: JsonConverter(typeof(DurableKeyJson))] string Event,
    [property: JsonConverter(typeof(DurableKeyJson))] string Instance,
    [property: JsonConverter(typeof(DurableKeyJson))] string Wait,
    long Creation = 0)
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? Tenant { get; init; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal long FoundationOccurrence { get; init; }

    internal Guid? FoundationIncarnation { get; init; }

    public string Encode() => Json.Write(this);
    public static EventMatch Decode(string text) => Json.Read<EventMatch>(text);
}

internal static class EventRouting
{
    internal static EventMatch? MatchFor(Message message)
    {
        if (message.Kind != Kinds.Event) return null;
        if (message.ProjectedEvent is { } projected) return projected;
        if (message.EventMatch is not { } match) return null;
        return FoundationEventDelivery.HasDigest(message)
            ? FoundationEventDelivery.ReadHeader(message, out _)
            : EventMatch.Decode(match);
    }

    /// <summary>
    /// The logical wire envelope for a match. A start carries its placement partition until the store
    /// allocates the physical target and returns it with the acceptance receipt.
    /// </summary>
    internal static Message Deliver(EventRow e, SubscriptionRow s, int partitions = 1) => s.Start is null
        ? new(s.Creation > 0 ? FormattableString.Invariant($"evq:{e.Id.Length}:{e.Id}:{CreationAddress.Origin(s.Instance, s.Creation)}:{s.Wait}")
            : $"ev:{e.Id}:{s.Instance}:{s.Wait}", new InstanceRef(s.Instance), Kinds.Event, e.Payload, KeepUntil: e.KeepUntil,
            TargetCreation: s.Creation > 0 ? s.Creation : null)
        : new($"ev:{e.Id}::{s.Wait}", InstanceRef.In(InstanceRef.Spread($"{e.Id}:{s.Wait}", partitions), ""), Kinds.Event, e.Payload, Start: s.Start, KeepUntil: e.KeepUntil);

    /// <summary>
    /// What a delivery is for: the event's id and the wait it was delivered to, read back from the derived id (merge,
    /// friction F-N3: a model need not know the id's format). Null for a message that is no delivery.
    /// </summary>
    public static (string Event, string Wait)? Delivered(Message m)
    {
        if (m.Kind == Kinds.Event && FoundationEventDelivery.HasDigest(m) && MatchFor(m) is { } compact)
            return (compact.Event, compact.Wait);
        if (m.Kind == Kinds.Event && m.Start is null && m.TargetCreation is > 0 && m.Id.StartsWith("evq:", StringComparison.Ordinal))
        {
            var split = m.Id.IndexOf(':', 4);
            if (split < 0 || !int.TryParse(m.Id.AsSpan(4, split - 4), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var length) || length > m.Id.Length - split - 1) return null;
            var start = split + 1;
            var qualifiedMarker = $":{CreationAddress.Origin(m.Target.Id, m.TargetCreation.Value)}:";
            if (!m.Id.AsSpan(start + length).StartsWith(qualifiedMarker, StringComparison.Ordinal)) return null;
            return (m.Id.Substring(start, length), m.Id[(start + length + qualifiedMarker.Length)..]);
        }
        if (m.Kind != Kinds.Event || !m.Id.StartsWith("ev:", StringComparison.Ordinal)) return null;
        if (MatchFor(m) is { } match) return (match.Event, match.Wait);
        var marker = m.Start is null ? $":{m.Target.Id}:" : "::";
        var at = m.Id.LastIndexOf(marker, StringComparison.Ordinal);
        return at < 3 ? null : (m.Id[3..at], m.Id[(at + marker.Length)..]);
    }

    /// <summary>Both sides of the match insert the same engine-derived envelope. An HTTP waiter may attach its response handle.</summary>
    public static EventDelivery Route(EventRow e, SubscriptionRow s, int partitions = 1, string? replyTo = null)
    {
        if (e.Key != s.Key) throw new ArgumentException("The event and subscription must name the same key.", nameof(s));
        return new EventRoute(e, s).Delivery(partitions, replyTo);
    }

    /// <summary>The publisher's side: insert the event, and only then read who waits for it.</summary>
    public static async ValueTask PublishAsync(IWorkerStore store, EventRow e, int partitions = 1, CancellationToken cancellationToken = default, Action<EventRoute, EventAcceptance>? matched = null)
    {
        await store.PublishAsync(e, cancellationToken);
        foreach (var match in await store.PublishedMatchesAsync(e, cancellationToken))
        {
            var accepted = await store.AddEventAsync(match.Delivery(partitions), cancellationToken);
            matched?.Invoke(match, accepted);
        }
    }

    /// <summary>
    /// The registrar's side of a start subscription: insert it, and only then read the events of its key that are still
    /// kept. Like a publisher, the registrar retries until both are done.
    /// </summary>
    public static async ValueTask SubscribeAsync(IWorkerStore store, SubscriptionRow start, int partitions, CancellationToken cancellationToken = default, Action<EventRoute, EventAcceptance>? matched = null)
    {
        await store.SubscribeAsync(start, cancellationToken);
        await CatchUpAsync(store, start, partitions, cancellationToken, matched);
    }

    public static async ValueTask CatchUpAsync(IWorkerStore store, SubscriptionRow start, int partitions, CancellationToken cancellationToken = default, Action<EventRoute, EventAcceptance>? matched = null)
    {
        foreach (var match in await store.KeptMatchesAsync([start], cancellationToken))
        {
            var accepted = await store.AddEventAsync(match.Delivery(partitions), cancellationToken);
            matched?.Invoke(match, accepted);
        }
    }
}
