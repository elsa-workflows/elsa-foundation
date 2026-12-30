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

    /// <summary>The operator's message that this turn answers or keeps, if it has one. A store compares it with the stored message.</summary>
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

/// <summary>Writes an actor for the first time, with what its turns so far made of it.</summary>
internal sealed class StartActor : TurnCommand;

/// <summary>A later turn of an actor: the messages it took, the state it has now, and what it sent, started and waits for.</summary>
internal sealed class ContinueActor : TurnCommand;

/// <summary>Applies an operator's command to an actor that is not parked: suspends it, resumes it or ends it.</summary>
internal sealed class ApplyOperatorCommand(Message @operator) : TurnCommand
{
    public override Message Operator { get; } = @operator;
}

/// <summary>Refuses one message without a turn, for example the start of a workflow that no host can run.</summary>
internal sealed class RefuseInput(Message refused) : TurnCommand
{
    public Message Refused { get; } = refused;
}

/// <summary>Deletes an ended actor: its row, its waits and its history. An operator's Terminate that also deletes ends the actor first.</summary>
/// <param name="operator">The operator's message that asked for it. Null on a host whose store does not check operator messages.</param>
internal sealed class DeleteActor(Message? @operator) : TurnCommand
{
    public override Message? Operator { get; } = @operator;
}

/// <summary>
/// Settles messages for which the actor runs no turn, so its state stays as it is. Mostly they arrived after the actor ended.
/// A message that no longer applies to a running actor is settled the same way: the deadline of a job that has finished, or an
/// operator's command that names a state the actor is not in.
/// </summary>
/// <param name="operator">The operator's message among them whose caller waits for an answer, if there is one.</param>
internal sealed class SettleWithoutTurn(Message? @operator) : TurnCommand
{
    public override Message? Operator { get; } = @operator;
}

/// <summary>
/// Parks an actor whose turn failed: the actor stops with its fault, and the messages of that turn stay with it until an
/// operator decides. A message that reaches a parked actor, and a retry that fails again, park it once more with those messages.
/// </summary>
/// <param name="inputs">The kept messages as they were delivered.</param>
/// <param name="inMemoryStart">Set when the actor was started in memory and no row of it is written yet: what this commit writes in its place.</param>
/// <param name="failedPublication">Set when the actor parks because an event that it published could not be delivered: the last attempt.</param>
/// <param name="operator">Set when the turn that failed was an operator's command: the park opens without it, and the command stays in the inbox.</param>
internal sealed class ParkActor(IReadOnlyList<Message> inputs, InlineParkWitness? inMemoryStart, PublicationAttempt? failedPublication,
    Message? @operator) : TurnCommand
{
    public override Message? Operator { get; } = @operator;
    public IReadOnlyList<Message> Inputs { get; } = inputs;
    public InlineParkWitness? InMemoryStart { get; } = inMemoryStart;
    public PublicationAttempt? FailedPublication { get; } = failedPublication;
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

/// <summary>Refuses an operator's command on a parked actor, or on one that a recovery has resumed since. The actor goes on as it was.</summary>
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

/// <summary>Saves the result of a background job that ended while its actor is parked. The actor itself does not change.</summary>
internal sealed class SaveParkedJobResult(ParkedRootJobCompletion result) : TurnCommand
{
    public ParkedRootJobCompletion Result { get; } = result;
}
