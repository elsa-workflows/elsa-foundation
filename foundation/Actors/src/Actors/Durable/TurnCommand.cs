using Elsa.Actors.Admissions;
using Elsa.Actors.Storage;

namespace Elsa.Actors.Durable;

/// <summary>
/// What kind of turn a <see cref="TurnCommit"/> is, with what only that kind writes. The owner of the actor chooses it, and a
/// store handles it by its type.
/// </summary>
/// <remarks>
/// The set is closed: every command is sealed and the constructors of the abstract ones are private protected, so only the engine and the assemblies
/// it names as friends (its stores and its tests) can add a kind, also if this type is made public. A store can therefore
/// handle each kind and refuse the rest. A public record would not be closed, because an abstract record has a protected
/// copy constructor.
/// </remarks>
internal abstract class TurnCommand
{
    private protected TurnCommand() { }

    /// <summary>The operator's message that this turn answers, if it has one. A store compares it with the stored message.</summary>
    public virtual Message? Operator => null;
}

/// <summary>The owner's whole decision about an operator's message. A store checks that it still holds, and writes it.</summary>
internal abstract class OperatorDecision : TurnCommand
{
    private protected OperatorDecision(Message @operator, long revision) => (Operator, Revision) = (@operator, revision);

    public override Message Operator { get; }

    /// <summary>The revision at which the owner decided. The decision only holds while the stored actor still has it.</summary>
    public long Revision { get; }

    /// <summary>
    /// Whether <paramref name="turn"/> settles the operator's message and does nothing that this decision leaves out. A store
    /// refuses any other turn, because it writes the decision alone.
    /// </summary>
    public virtual bool Covers(TurnCommit turn) =>
        turn.Consumed.Concat(turn.Done).SequenceEqual([Operator.InboxKey]) && turn.Journal is not null == WritesHistory &&
        turn.Sent.Count + turn.Unsubscribed.Count + (turn.Held?.Count ?? 0) == 0 && turn == Written(turn);

    /// <summary>Whether the actor's history has an entry about this decision.</summary>
    private protected virtual bool WritesHistory => true;

    /// <summary>What a store writes of <paramref name="turn"/> besides the decision: its journal entry and its waits for events.</summary>
    private protected virtual TurnCommit Written(TurnCommit turn) =>
        new(turn.Instance, turn.Row, turn.Expected, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed, turn.Unsubscribed, turn.Journal, Held: turn.Held)
            { Command = this };
}

/// <summary>The first turn of an actor whose start is stored.</summary>
/// <param name="start">The message that started the actor, as it was delivered.</param>
internal sealed class StartActor(Message start) : TurnCommand
{
    public Message Start { get; } = start;

    /// <summary>
    /// Whether <paramref name="turn"/> takes only the start and does nothing that a first turn can't do. A store refuses any other turn.
    /// </summary>
    public bool Covers(TurnCommit turn) => turn.Row?.Revision == 1 && NewActor.Covers(turn, Start) &&
        turn.Consumed.SequenceEqual([Start.InboxKey]) && turn.Done.Count == 0 && NewActor.LeavesNothingAtItsEnd(turn) && OrdinaryTurn.Covers(turn, this);
}

/// <summary>
/// Writes an actor that was started in memory. Nothing about it is stored yet, not even its start, and it can have had many turns by now.
/// </summary>
/// <param name="origin">The start, as the owner took it.</param>
internal sealed class StoreInMemoryActor(InMemoryStart origin) : TurnCommand
{
    public InMemoryStart Origin { get; } = origin;

    /// <summary>What the actor keeps for a recovery, when it failed and stops with this commit.</summary>
    public InMemoryPark? Park { get; init; }

    /// <summary>
    /// Whether <paramref name="turn"/> writes this actor and does nothing that a store leaves out. A store refuses any other turn. The turn settles
    /// no message, because none is stored.
    /// </summary>
    public bool Covers(TurnCommit turn) => NewActor.Covers(turn, Origin.Creator) && turn.Row!.FoundationDispatchHeader is { } header &&
        // No stored start tells the store whose actor this is.
        Origin.Creator.FoundationRootBinding == (turn.Instance, header.Tenant, header.Reference) &&
        turn.Consumed.Count + turn.Done.Count + turn.Unsubscribed.Count == 0 && turn.FoundationRetainedResponse is null &&
        (Park is { } park ? Covers(turn, park) : NewActor.LeavesNothingAtItsEnd(turn) &&
            OrdinaryTurn.Covers(turn with { Row = turn.Row.WithoutInlineBirth() }, this));

    private bool Covers(TurnCommit turn, InMemoryPark park) =>
        turn.Row is { Status: InstanceStatus.Faulted, Fault: { } fault, Jobs: null, Children: null } row &&
        (park.Before is { } before
            // The last state it had, so that a recovery goes on from there.
            ? before is { Status: InstanceStatus.Running, Suspended: false } &&
                row == before with { Status = InstanceStatus.Faulted, Revision = before.Revision + 1, Fault = fault }
            : row is { Revision: 1, FoundationNullState: true } && park.Inputs is [{ Envelope: var failed }] && ReferenceEquals(failed, Origin.Creator)) &&
        turn.Sent.Count + turn.Subscribed.Count + (turn.Held?.Count ?? 0) + (turn.FoundationKept?.Count ?? 0) == 0 &&
        turn == new TurnCommit(turn.Instance, row, null, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed, turn.Unsubscribed, turn.Journal,
            Unsubscribe: true, Held: turn.Held) { Command = this, OpensPark = true, FoundationKept = turn.FoundationKept, Header = turn.Header };

    /// <summary>Whether the start has to be stored with its first turn, in one transaction with the host's protection of its executable.</summary>
    public bool MustShareCommit => Origin.Creator.Start is { RequiresInlineCommit: true };

    /// <summary>
    /// Whether the start can share its transaction with other starts and with the host's protection of their executables. That takes a first turn that did not
    /// park the run and reached no other actor: it starts no child and publishes no event.
    /// </summary>
    public bool CanShareCommit(TurnCommit turn) => Park is null &&
        turn is { Row.Revision: 1, FoundationRootPublications: null, FoundationRootChildSends: null or { Count: 0 } };
}

/// <summary>What holds for a commit that writes a new actor, also when the actor failed: it is the actor that the start asks for.</summary>
file static class NewActor
{
    // The owner puts one and the same header in the turn and in the row, so the labels need no comparison by content.
    public static bool Covers(TurnCommit turn, Message start) => turn.Expected is null && turn.Journal is not null && turn.Instance == start.Target.Id &&
        turn.Row is { Suspended: false, NextJobGeneration: not null, FoundationDispatchHeader: { } dispatch } row &&
        dispatch.Header == turn.Header && start.Start is { } spec &&
        (row.Id, row.Model, row.Definition, row.History, row.Parent) == (turn.Instance, spec.Model, spec.Definition, spec.History, spec.Parent);

    /// <summary>Whether the actor still runs, or ended with no message, job or child that has to be cleared. A store writes no wait of an actor that ended.</summary>
    public static bool LeavesNothingAtItsEnd(TurnCommit turn) => turn.FoundationSelfRecalls is null && turn.FoundationCascade is null &&
        (turn.Row!.Status == InstanceStatus.Running || turn.Sent.Count == 0 && turn.Row.Jobs is null);
}

/// <summary>A later turn of an actor: the messages it took, the state it has now, and what it sent, started and waits for.</summary>
/// <param name="inputs">The messages as they were delivered, in the order in which the actor took them.</param>
internal sealed class ContinueActor(IReadOnlyList<Message> inputs) : TurnCommand
{
    /// <summary>The stored result of a job is always the only one.</summary>
    public IReadOnlyList<Message> Inputs { get; } = inputs;

    /// <summary>
    /// The attempt that ran the job, when <see cref="Inputs"/> is a result that its worker handed to the owner in memory. The turn then ends the job
    /// as well.
    /// </summary>
    public WorkerJobGrant? EndsJob { get; init; }

    /// <summary>Whether the actor runs but takes nothing but commands now. Its parent can still end it.</summary>
    public bool CommandsOnly { get; init; }

    /// <summary>Whether <paramref name="turn"/> takes these messages and does nothing that a later turn can't do. A store refuses any other turn.</summary>
    public bool Covers(TurnCommit turn) => turn.Expected is not null &&
        Inputs.Count > 0 && (Inputs.Count == 1 || !Inputs.Any(input => input.FoundationJobResult)) && !Inputs.Any(input => input.Operator is not null) &&
        Inputs.Select(input => input.InboxKey).ToHashSet().SetEquals([.. turn.Consumed, .. turn.Done]) &&
        (EndsJob is null || Inputs is [{ FoundationJobResult: true } result] && result.JobGeneration == EndsJob.Job.Generation &&
            result.Read<JobFinished>().Key == EndsJob.Job.Key) && OrdinaryTurn.Covers(turn, this);
}

/// <summary>Applies an operator's command to an actor that is not parked: suspends it, resumes it or ends it.</summary>
internal sealed class ApplyOperatorCommand(Message @operator, long revision) : OperatorDecision(@operator, revision)
{
    /// <summary>Whether the actor runs but takes nothing but commands now, because it is suspended or its type withholds its messages.</summary>
    public bool CommandsOnly { get; init; }

    public override bool Covers(TurnCommit turn) => turn.Expected == Revision && turn.Consumed.Concat(turn.Done).SequenceEqual([Operator.InboxKey]) &&
        turn.Journal is not null == (Operator.Kind == Kinds.Terminate) && turn.Sent.Count == 0 && OrdinaryTurn.Covers(turn, this) && Operator.Kind switch
        {
            Kinds.Terminate => turn.Row?.Status == InstanceStatus.Cancelled,
            Kinds.Suspend or Kinds.Resume => turn.Row?.Status == InstanceStatus.Running && turn.Row.Suspended == (Operator.Kind == Kinds.Suspend),
            _ => false
        };
}

/// <summary>What a store writes of a turn that leaves the actor running or ended. It refuses a turn that did more, so that no effect is lost without a trace.</summary>
file static class OrdinaryTurn
{
    public static bool Covers(TurnCommit turn, TurnCommand command) => turn.Row?.Id == turn.Instance &&
        (turn.Expected is not { } before || turn.Row.Revision == before + 1) && (turn.Held?.Count ?? 0) == 0 && turn == Written(turn, command);

    private static TurnCommit Written(TurnCommit turn, TurnCommand command) => new(turn.Instance, turn.Row is { } row ? Written(row) : null, turn.Expected,
        turn.Consumed, turn.Done, turn.Sent, turn.Subscribed, turn.Unsubscribed, turn.Journal, Unsubscribe: turn.Row?.Status != InstanceStatus.Running,
        Held: turn.Held)
    {
        Command = command, Header = turn.Header, FoundationSelfRecalls = turn.FoundationSelfRecalls, FoundationCascade = turn.FoundationCascade,
        FoundationRootChildSends = turn.FoundationRootChildSends, Contributions = turn.Contributions, JobStarts = turn.JobStarts,
        FoundationRetainedResponse = turn.FoundationRetainedResponse
    };

    private static InstanceRow Written(InstanceRow row) => new(row.Id, row.Model, row.Definition, row.Status, row.State, row.Revision, row.Parent,
        Jobs: row.Jobs, History: row.History, Suspended: row.Suspended, Children: row.Children, StateVersion: row.StateVersion, Creation: row.Creation,
        StartIntent: row.StartIntent, ParentCreation: row.ParentCreation)
    {
        NextJobGeneration = row.NextJobGeneration, FoundationNullState = row.FoundationNullState, FoundationDispatchHeader = row.FoundationDispatchHeader
    };
}

/// <summary>Settles messages for which the actor runs no turn, so the actor itself does not change.</summary>
internal abstract class SettlementCommand : TurnCommand
{
    private protected SettlementCommand() { }

    /// <summary>
    /// Whether <paramref name="turn"/> settles the messages of this command and does nothing else. A store refuses any other turn,
    /// because it settles the messages alone.
    /// </summary>
    public bool Covers(TurnCommit turn) => Settles([.. turn.Done, .. turn.Consumed]) &&
        turn.Sent.Count + turn.Subscribed.Count + turn.Unsubscribed.Count + (turn.Held?.Count ?? 0) == 0 &&
        turn == new TurnCommit(turn.Instance, null, null, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed, turn.Unsubscribed, null, Held: turn.Held)
            { Command = this };

    private protected abstract bool Settles(IReadOnlyList<InboxKey> messages);
}

/// <summary>
/// Settles messages that no longer matter to the actor, because they arrived after it ended. The in-memory store also settles
/// messages that no longer apply to a running actor this way.
/// </summary>
/// <param name="operator">The operator's message whose caller waits for an answer, if it is that one that is settled.</param>
internal sealed class SettleWithoutTurn(Message? @operator) : SettlementCommand
{
    public override Message? Operator { get; } = @operator;

    private protected override bool Settles(IReadOnlyList<InboxKey> messages) =>
        messages.Count > 0 && (Operator is null || messages.SequenceEqual([Operator.InboxKey]));
}

/// <summary>Refuses one message, for example the start of a workflow that no host can run.</summary>
internal sealed class RefuseInput(Message refused) : SettlementCommand
{
    public Message Refused { get; } = refused;

    private protected override bool Settles(IReadOnlyList<InboxKey> messages) => messages.SequenceEqual([Refused.InboxKey]);
}

/// <summary>
/// Ends a background job of a running actor whose deadline has passed: a result that says so takes the place of the job's ticket and
/// its deadline. The actor's state stays as it is, because the actor takes the result in a turn of its own.
/// </summary>
/// <param name="revision">The revision at which the actor waited for the job.</param>
internal sealed class TimeOutJob(JobRegistration job, long deadline, long revision) : TurnCommand
{
    public JobRegistration Job { get; } = job;
    public long Deadline { get; } = deadline;
    public long Revision { get; } = revision;

    /// <summary>
    /// Whether <paramref name="turn"/> replaces the ticket and the deadline by the result and does nothing else. A store refuses any
    /// other turn, because it writes only the new revision of the actor's row.
    /// </summary>
    public bool Covers(TurnCommit turn) =>
        turn.Expected == Revision && turn.Row?.Revision == Revision + 1 && turn.Consumed.Count == 2 && turn.Done.Count == 0 &&
        turn.Sent is [var result] && result == RootJobTicket.TimedOut(turn.Instance, Job) &&
        turn.Subscribed.Count + turn.Unsubscribed.Count + (turn.Held?.Count ?? 0) == 0 &&
        turn == new TurnCommit(turn.Instance, turn.Row, turn.Expected, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed, turn.Unsubscribed, null, Held: turn.Held)
            { Command = this };
}

/// <summary>
/// Deletes an ended or a parked actor: its row, its waits and its history. An operator's Terminate that also deletes ends the
/// actor first.
/// </summary>
/// <param name="operator">The operator's message that asked for it.</param>
internal sealed class DeleteActor(Message @operator, long revision) : OperatorDecision(@operator, revision)
{
    /// <summary>Whether the actor runs but takes nothing but commands now, because it is suspended or its type withholds its messages.</summary>
    public bool CommandsOnly { get; init; }

    // Ending and deleting an actor may keep the note that its caller got no response. A response is not kept.
    public override bool Covers(TurnCommit turn) => base.Covers(turn) && turn.Subscribed.Count == 0 && turn.Row is { Retired: true } &&
        (turn.FoundationRetainedResponse is null || Operator.Operator?.RootThenDelete == true && !turn.FoundationRetainedResponse.Present);

    private protected override TurnCommit Written(TurnCommit turn) => base.Written(turn) with
    {
        Unsubscribe = true, Delete = true, FoundationRetainedResponse = turn.FoundationRetainedResponse
    };
}

/// <summary>
/// Parks an actor whose turn failed: the actor stops with its fault, and the messages of that turn stay with it until an
/// operator decides. A message that reaches a parked actor, and a retry that fails again, are kept the same way.
/// </summary>
/// <param name="inputs">The kept messages as they were delivered.</param>
internal sealed class ParkActor(IReadOnlyList<Message> inputs) : TurnCommand
{
    /// <summary>The stored result of a job is always the only one, because a park remembers it apart from the other messages.</summary>
    public IReadOnlyList<Message> Inputs { get; } = inputs;

    /// <summary>Whether the actor stops with this commit. Otherwise it is parked already and keeps more messages.</summary>
    public bool Opens { get; init; }

    /// <summary>Whether the actor failed on the messages, or they arrived while it was parked.</summary>
    public ParkKeepReason Reason { get; init; }

    /// <summary>The operator's commands among the messages of the turn that failed. A park keeps none: they stay in the inbox, and the parked actor takes them next.</summary>
    public IReadOnlyList<Message> Returned { get; init; } = [];

    /// <summary>Set when the actor parks because an event that it published could not be delivered. A recovery does not deliver it as a message.</summary>
    public UnpublishedEvent? Unpublished { get; init; }

    /// <summary>
    /// Whether <paramref name="turn"/> takes the messages of this park and does nothing that the park leaves out. A store refuses
    /// any other turn, because it writes the park alone.
    /// </summary>
    public bool Covers(TurnCommit turn) => KeepsWhatAParkCan && Takes(turn.Done) &&
        // An actor that ended can have failed too, but it never parks: no operator's command could settle what it kept.
        turn.Row is { Status: InstanceStatus.Faulted, FoundationDispatchHeader: { Terminal: null } } &&
        turn.Consumed.Count + turn.Sent.Count + turn.Subscribed.Count + turn.Unsubscribed.Count + (turn.Held?.Count ?? 0) == 0 &&
        turn.Journal is null == (Reason == ParkKeepReason.Arrived) && turn == Written(turn) &&
        (turn.Expected is not null || CoversFirstTurn(turn));

    // The actor never ran, so all it can keep is its start. An actor with a parent tells the parent that it failed.
    private bool CoversFirstTurn(TurnCommit turn) => Opens && Returned.Count == 0 && Unpublished is null &&
        Inputs is [var start] && NewActor.Covers(turn, start) && turn.Row is { Revision: 1, Jobs: null, Children: null } row &&
        row.Parent is null == turn.FoundationRootChildSends is null;

    private bool KeepsWhatAParkCan => (Opens ? Reason == ParkKeepReason.Consumed : Returned.Count == 0 && Unpublished is null) &&
        !Inputs.Any(input => OperatorEnvelope.IsOccurrence(input.InboxKey)) &&
        (!Inputs.Any(input => input.FoundationJobResult) || Opens && Inputs.Count == 1);

    private bool Takes(IReadOnlyList<InboxKey> settled)
    {
        var messages = Inputs.Concat(Returned).Append(Unpublished?.Input).OfType<Message>().Select(message => message.InboxKey).ToHashSet();
        return messages.Count > 0 && messages.Count == settled.Count && messages.SetEquals(settled);
    }

    // A park that opens also tells the parent that the actor has failed. One of a first turn writes the header of the new actor.
    private TurnCommit Written(TurnCommit turn) => new(turn.Instance, turn.Row, turn.Expected, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed,
        turn.Unsubscribed, turn.Journal, Unsubscribe: Reason == ParkKeepReason.Consumed, Held: turn.Held)
    {
        Command = this, OpensPark = Opens, FoundationKept = turn.FoundationKept, Header = turn.Expected is null ? turn.Header : null,
        FoundationRootChildSends = Opens ? turn.FoundationRootChildSends : null,
        FoundationPublicationSequence = Unpublished is null ? null : turn.FoundationPublicationSequence,
        FoundationCatchUpFailed = Unpublished is null ? null : turn.FoundationCatchUpFailed
    };
}

/// <summary>Lets a parked actor run again from the state it had before it failed, with the messages that arrived since.</summary>
internal sealed class RecoverParkedActor(Message @operator, long revision) : OperatorDecision(@operator, revision)
{
    /// <summary>The jobs that go on.</summary>
    public string? Jobs { get; init; }
    /// <summary>The message on which the actor failed, when the operator asked to deliver it again.</summary>
    public FoundationFailedParkDelivery? Retried { get; init; }
    /// <summary>The message on which the actor failed, when it is not delivered again.</summary>
    public FoundationFailedParkDelivery? Skipped { get; init; }
    /// <summary>The timers the actor still waits for and that are no longer in its inbox.</summary>
    public IReadOnlyList<ParkTimerRecipe> Rearms { get; init; } = [];
}

/// <summary>
/// Clears what a parked actor keeps, for a Terminate or a Delete, and ends the actor when that is all of it. Otherwise it clears
/// the first page, and the actor stays parked until the next command clears more. When nothing protects the actor from a Delete,
/// the last page is a <see cref="DeleteActor"/> instead.
/// </summary>
/// <param name="operator">The operator's message that asked for it, or the message to itself with which the actor goes on clearing.</param>
internal sealed class EndParkedActor(Message @operator, long revision) : OperatorDecision(@operator, revision)
{
    /// <summary>How many of the oldest messages this commit clears, when the actor keeps too many for one commit. Null when it clears all of them and ends the actor.</summary>
    public int? Page { get; init; }

    /// <summary>Whether the actor ends as failed instead of cancelled, because something protects it from the Delete that cleared it.</summary>
    public bool StaysFailed { get; init; }

    public override bool Covers(TurnCommit turn) => base.Covers(turn) && turn.Subscribed.Count == 0 &&
        (turn.FoundationRootChildSends is not null || turn.FoundationCascade is null && (Page is not null || StaysFailed || turn.Row?.Parent is null));

    // The first page of a clearing and its end have an entry. The pages between them don't.
    private protected override bool WritesHistory => Page is null || Operator.Operator?.RootParkClear != true;

    // An end also drops the actor's waits, tells its parent, and ends its children and jobs.
    private protected override TurnCommit Written(TurnCommit turn) => Page is not null ? base.Written(turn) : base.Written(turn) with
    {
        Unsubscribe = true, FoundationRootChildSends = turn.FoundationRootChildSends, FoundationCascade = turn.FoundationCascade
    };
}

/// <summary>Refuses an operator's command and records why. The actor goes on as it was.</summary>
internal sealed class RefuseOperatorCommand(Message @operator, long revision) : OperatorDecision(@operator, revision)
{
    /// <summary>Whether the actor runs but takes nothing but commands now, because it is suspended or its type withholds its messages.</summary>
    public bool CommandsOnly { get; init; }

    /// <summary>
    /// Set when the last page of a deletion could not read whether something protects the actor, and tries again: after how many milliseconds.
    /// </summary>
    public long? RetryDelay { get; init; }

    /// <summary>
    /// Whether the deletion gives up, because its last page failed too often. The actor stays parked with the messages that are left, and takes
    /// other commands again.
    /// </summary>
    public bool StopsClearing { get; init; }

    // Any other refusal would settle the message with which an actor goes on clearing, and the clearing would stand still.
    public override bool Covers(TurnCommit turn) => base.Covers(turn) && turn.Subscribed.Count == 0 &&
        (Operator.Operator?.RootParkClear != true || RetryDelay is not null || StopsClearing);
}

/// <summary>Delivers one page of a published event: to actors that wait for it, or to those it starts.</summary>
/// <param name="deadline">The commit fails from this moment on, in database time, because another attempt may have begun.</param>
internal sealed class DeliverPublishedEvent(PublicationAttempt attempt, long deadline) : TurnCommand
{
    public PublicationAttempt Attempt { get; } = attempt;
    public long Deadline { get; } = deadline;
}

/// <summary>Counts an attempt to deliver a published event that failed. After the last one the event is given up.</summary>
internal sealed class FailPublishedEvent(PublicationAttempt attempt, bool isLast) : TurnCommand
{
    public PublicationAttempt Attempt { get; } = attempt;
    public bool IsLast { get; } = isLast;
}
