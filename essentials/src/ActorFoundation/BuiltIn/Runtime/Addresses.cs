using System.Globalization;

namespace Kernel.Runtime;

/// <summary>
/// An actor's address. The id embeds the partition, its scope under the built-in runtime: "3/order-17". The name keeps
/// the kernel's word for the actors it has so far, workflow instances.
/// </summary>
public readonly record struct InstanceRef(string Id)
{
    public bool EventStartAddress => Id.StartsWith("e", StringComparison.Ordinal) && Id.IndexOf('/') > 1;
    public bool ChildAddress => Id.StartsWith('g');
    public bool GeneratedAddress => EventStartAddress || ChildAddress;
    public int Partition => int.Parse(Id.AsSpan(GeneratedAddress ? 1 : 0, Id.IndexOf('/') - (GeneratedAddress ? 1 : 0)), CultureInfo.InvariantCulture);
    public static InstanceRef ForEvent(int partition, string unique) => new($"e{partition}/{unique}");
    public static InstanceRef ForChild(int destination, int issuer, long epoch, long ordinal) =>
        new(FormattableString.Invariant($"g{destination}/child/{issuer}.{epoch}.{ordinal}"));

    public static InstanceRef In(int partition, string name) => new($"{partition}/{name}");

    /// <summary>A partition for a name, the same on every node: placement, the runtime's business.</summary>
    public static int Spread(string name, int partitions)
    {
        var hash = 2166136261;
        foreach (var c in name) hash = (hash ^ c) * 16777619;
        return (int)(hash % (uint)partitions);
    }
    public override string ToString() => Id;
}

/// <summary>
/// Deliberate defects. Each switches off one rule of the protocol so that the simulation can show it notices.
/// The first group are mutations of the current design; the second are behaviours of an earlier draft or of a
/// literal reading of the sketch, kept so that the seed that exposed each one stays replayable (see FINDINGS.md).
/// One enum for the three layers, at the lowest of them, so that every flaw keeps its bit and every seed its meaning.
/// </summary>
[Flags]
public enum Flaw : long
{
    None = 0,
    FenceWithoutEpoch = 1 << 0,
    FenceWithoutPosition = 1 << 1,
    CommitDespiteFence = 1 << 2,
    NoResetAfterFailedCommit = 1 << 3,
    DeliverBeforeCommit = 1 << 4,
    PollWithoutSkip = 1 << 5,
    KeepConsumedMessages = 1 << 6,
    DeleteWithoutCount = 1 << 7,

    WallClockTimers = 1 << 10,
    DeleteOutsideCommands = 1 << 11,
    RunBeforeMark = 1 << 12,
    VolatileJobTicket = 1 << 13,
    MeetWithoutTicket = 1 << 14,
    PollRace = 1 << 15,
    HandOverWhileBehind = 1 << 16,
    BumpAllInherited = 1 << 17,
    EveryTakeCounts = 1 << 18,
    CorrelationForgets = 1 << 20,   // read by the simulation: the correlation model does not keep events for later waits
    StableNodeName = 1 << 19,      // read by the simulation: a restarted process keeps its predecessor's name

    // Round 3: each piece's rule, switched off.
    GreedyBalancer = 1 << 21,      // a node takes every free partition and never releases a surplus
    TrialPerPartition = 1 << 22,   // a trial is alone in its partition only, not in its process
    ProjectorBlindWrite = 1 << 23, // the projector's write does not check that its position is still where it read it
    EmitBeforeCommit = 1 << 24,    // what a turn emits is released when the turn ends, before its commit lands
    ReplyTwice = 1 << 25,          // a request takes a second answer that arrives after its first
    NoDeadline = 1 << 26,          // a request waits until something answers it
    DeliverWhileSuspended = 1 << 27, // a suspended instance is given its messages
    NoShelf = 1 << 28,             // a suspect that cannot be tried keeps its row unseen
    SuspendDuringTrial = 1 << 29,  // an instance may be suspended while it has a message on trial
    TerminateRootOnly = 1 << 30,   // a terminate ends its instance and not the instances it started
    HoldLoses = 1L << 31,          // a held message is consumed like the rest
    HoldKeepsTrial = 1L << 32,     // a held message that was on trial stays on trial in its row
    SkipUpgrade = 1L << 33,        // a row at an older state version is read as the current one
    TurnNewerState = 1L << 34,     // a model turns a row that a newer version of it wrote
    RebindForgotten = 1L << 35,    // a rebind is not written to the row
    StartWithoutRead = 1L << 36,   // read by the simulation: a registrar of a start subscription does not read the events kept
    CancelKnownChildren = 1L << 37, // read by the simulation: a parent cancels only the children that have reported back
    EvictBusy = 1L << 38,          // an instance whose commit is in flight may be evicted
    DeleteLeavesJournal = 1L << 39, // a delete leaves the instance's journal rows
    ProjectorStopsAtGap = 1L << 40, // the projector stops at the first missing position, as in section 10
    JobPoisonAsError = 1L << 43,   // mutation: a poisoned job becomes an error result instead of parking its instance
    IgnoreJobGeneration = 1L << 46, // mutation: a queued old job may borrow a new generation's lease
    HideDeliveryHistory = 1L << 48,  // mutation: suppress the delivery-history hint
    IgnoreLeaseDeadline = 1L << 47, // mutation: start new work after the local safe deadline
    TrialBeforeLoad = 1L << 41,    // for the measurement of section 21: a trial may start before its instance is loaded and idle

    // Round 4 (FINDINGS 25).
    ForgetShortWaits = 1L << 44,   // an Ephemeral instance written after waiting in memory leaves its timers and jobs in memory only; a stand-down does not write it
    NoWriteFirst = 1L << 45,       // a command or a message from outside is given to an instance held in memory without writing it first
    KeepExpiredCallers = 1L << 42, // an owner keeps a caller's reply address past its deadline: it pins the instance and is still sent replies

    // K1 slice 5: a placement cost, witnessed by sim --placement-check, not by the random sim.
    ContiguousOnlyBalancer = 1L << 49, // a node keeps one contiguous range, its fair one by rank: a join or a leave moves more than the fewest

    // K1 slice 7: the rules of a worker that owns a set of virtual partitions, each caught by the random sim's set worlds.
    FenceSubset = 1L << 50,        // the k-row fence lands the part of a flush whose fences still match, and drops the rest
    SeenAtNodeEpoch = 1L << 51,    // a Seen or Trial mark records the highest epoch of the batch's set, not its own partition's
    SuspectAcrossPartitions = 1L << 52, // the suspect test asks whether this process held the mark's epoch in any partition
    ChildIssuerPerWorker = 1L << 53, // one child id issuer, at the worker's lowest partition, for the parents of every partition
    TrialSparesOtherPartitions = 1L << 54, // a trial holds back only its own partition of the worker's set

    // K1b slice 1: the node lease's store rules, each caught by its store conformance case (NL-2, NL-5).
    TakeIgnoresNodeLease = 1L << 55, // a node-lease take treats every owner's node record as expired, so it takes from a live process
    PlainReadEmptyFence = 1L << 56,  // the fence of a batch with no journal rows is a plain read that holds no row, so a take lands after it

    // K1b slice 6a: the node lease's Worker and host rules, each caught by sim --node-lease-mutations (NL-3, NL-8, NL-10).
    HeartbeatIgnoresAnswer = 1L << 57, // the answer's stand-down side is skipped: a partition taken from the process is not stood down
    KeepUnheldRows = 1L << 58,       // the answer is reconciled one way only: a row listed as the process's that it does not hold stays its
    ReleaseDuringTake = 1L << 59,    // the answer's release side ignores takes in flight and the generation, and frees rows a take brought back
    RenewRegardlessOfPasses = 1L << 60, // the pass gate counts every Worker live, so a wedged host keeps renewing
    TakeRenewsWedgedHost = 1L << 61, // a host whose gate is closed still takes, and its take renews its node record
    UnboundedJobResult = 1L << 62, // the driver publishes an oversized result instead of a bounded job fault
    HoldRetainsJobTicket = long.MinValue, // a held completion remains a runnable job ticket
}
