using Elsa.Actors.Admissions;
using Elsa.Actors.Storage;
using Elsa.Actors.Durable;
using Elsa.Actors.Partitions;

namespace Elsa.Actors.Commit;

/// <summary>
/// Turns what finished turns did (<see cref="TurnOutcome"/>) into what the store writes for them (<see cref="TurnCommit"/>).
/// It decides, per turn, which input rows are deleted, which are kept and marked done, which held messages become
/// rows, and what is left out because it lives in memory only. It holds no state and changes nothing it is given.
/// It reads the Worker's live messages without a lock, so it is called only where the Worker commits, once for each
/// batch: in its pass, or in a drain (of a stand-down or of a host that stops), which runs only when no commit is in flight.
/// </summary>
internal sealed class TurnCommitBuilder(IActorType type, Flaw flaws)
{
    /// <summary>
    /// One <see cref="TurnCommit"/> per outcome, in the same order.
    /// </summary>
    /// <param name="units">The finished turns of one batch.</param>
    /// <param name="promotionOf">The witness of a start that was handed over in memory and that this turn writes for the first time, if it is one.</param>
    /// <param name="held">Every message the worker holds, by id: tells a row from a message that exists in memory only.</param>
    public List<TurnCommit> Build(IReadOnlyList<TurnOutcome> units, Func<TurnOutcome, RootCreatorWitness?> promotionOf,
        IReadOnlyDictionary<InboxKey, Delivery> held)
    {
        var turns = units.Select(unit => Build(unit, promotionOf, held)).ToList();
        if (turns.Exists(turn => turn.FoundationReleasedHolds is { Count: > 0 }))
        {
            // A held message that a turn of this batch deletes or marks done is not released as well.
            var removed = turns.SelectMany(turn => turn.Consumed.Concat(turn.Done)).ToHashSet();
            for (var index = 0; index < turns.Count; index++)
                if (turns[index] is { FoundationReleasedHolds: { Count: > 0 } released } turn)
                    turns[index] = turn with { FoundationReleasedHolds = released.Where(id => !removed.Contains(id)).ToArray() };
        }
        return turns;
    }

    private TurnCommit Build(TurnOutcome unit, Func<TurnOutcome, RootCreatorWitness?> promotionOf, IReadOnlyDictionary<InboxKey, Delivery> held)
    {
        var conversions = unit.HeldJobResults;
        var kept = KeptInputs(unit);
        var durable = unit.Consumed.Where(i => i.Durable);
        bool Retained(Delivery item) => item.Message.KeepUntil is not null || kept?.ContainsKey(item.Message.InboxKey) == true ||
            (unit.FoundationPublicationSequence is not null || item.Message.ParkCatchUp is { Starts: true }) && unit.FoundationCatchUpFailed is { } failed &&
            failed.Attempts >= failed.Limit && failed.Key == item.Message.InboxKey;
        var consumed = durable.Where(i => !Retained(i)).Select(i => i.Message.InboxKey);
        var done = durable.Where(Retained).Select(i => i.Message.InboxKey);
        var settled = conversions?.Keys.Where(i => i.Durable).Select(i => i.Message.InboxKey) ?? [];
        var cancelled = Has(Flaw.VolatileJobTicket) ? [] : unit.Cancelled.Where(id => !held.InMemoryOnly(id) && unit.FoundationSelfRecalls?.Contains(id) != true);
        var promotions = conversions?.Values.Select(result => result.InboxKey).ToHashSet();
        if (unit.Row?.FoundationInlineBirth is not null && unit.Held.Count > 0)
        {
            promotions ??= [];
            promotions.UnionWith(unit.Held.Where(i => !i.Durable && conversions?.ContainsKey(i) != true).Select(i => i.Message.InboxKey));
        }
        var releases = unit.Row is { } row && type.SupportsFoundationOperator(row) && unit.Consumed is [var stimulus] &&
            type.RevisitsHeld(row.Model, row, stimulus)
            ? unit.Slot!.Inbox.Where(i => i.Held && i.Durable && !i.Taken && i.InboxOrder < stimulus.InboxOrder).Select(i => i.Message.InboxKey).ToArray()
            : null;
        var promotion = promotionOf(unit);
        var inMemoryStart = InlinePark(unit, promotion, held);
        var rootOperator = unit.Consumed is [var qualified] && qualified.Message.Operator is { } command &&
            (command.RootHeldReply || unit.Row?.FoundationDispatchHeader is not null ||
                unit.Delete && command is { QualifiedTerminal: not null } or { RootThenDelete: true } or { RootParkMark: not null })
                ? qualified.Message : null;
        return new TurnCommit(unit.Instance, unit.Row, unit.Expected,
            Has(Flaw.KeepConsumedMessages) ? [] : [.. consumed, .. settled, .. cancelled],
            Has(Flaw.KeepConsumedMessages) ? [] : done.ToList(),
            inMemoryStart is null ? unit.Sent.Where(m => !unit.Volatile.Contains(m.InboxKey)).ToList() : [],
            unit.Subscribed, unit.Unsubscribed, unit.Journal, unit.Unsubscribe,
            unit.Held.Where(i => i.Durable && conversions?.ContainsKey(i) != true).Select(i => i.Message.InboxKey).ToList(), unit.Delete)
        {
            Header = unit.Header,
            RootCreator = promotion ?? (unit is { Expected: null, OpensPark: false } &&
                unit.Consumed is [{ Durable: true, RootCreator: { } witness } source] && ReferenceEquals(source.Message, witness.Envelope)
                ? witness : null),
            Command = CommandOf(unit, rootOperator, kept, inMemoryStart),
            FoundationRootJobCompletion = unit.Row?.FoundationDispatchHeader is not null &&
                unit.Consumed is [{ IsWorkerJobCompletion: true, Original: { } original } completed] &&
                (completed.JobDeadline is null || type.RootTimedJobPublicationClock is not null)
                    ? new((original with { }).AsEngineTicket(), (completed.Message with { }).AsEngineTicket(),
                        completed.JobDeadline is null ? null : completed.CompletedAt) : null,
            FoundationSelfRecalls = unit.FoundationSelfRecalls,
            FoundationRootChildSends = unit.FoundationRootChildSends,
            FoundationRootPublications = unit.FoundationRootPublications,
            Contributions = unit.Contributions,
            FoundationRetainedResponse = unit.FoundationRetainedResponse,
            FoundationHeldPromotions = promotions,
            FoundationReleasedHolds = releases,
            OpensPark = unit.OpensPark,
            FoundationKept = kept,
            FoundationParkClear = unit.FoundationParkClear,
            FoundationRecoveryPage = unit.FoundationRecoveryPage,
            FoundationRetry = unit.FoundationRetry,
            FoundationRecoveryTimers = unit.FoundationRecoveryTimers,
            FoundationRecoveryJobs = unit.FoundationRecoveryJobs,
            FoundationRecoverySubscriptions = unit.FoundationRecoverySubscriptions,
            FoundationCatchUpStep = unit.FoundationCatchUpStep,
            FoundationCatchUpBefore = unit.FoundationCatchUpBefore,
            FoundationCatchUpExpected = unit.FoundationCatchUpExpected,
            FoundationCatchUpFailed = unit.FoundationCatchUpFailed,
            FoundationPublicationSequence = unit.FoundationPublicationSequence,
            FoundationCascade = unit.FoundationCascade
        };
    }

    /// <summary>
    /// What kind of turn this was. The order matters: a turn that deletes, parks or answers an operator is that before it is a
    /// start or a continuation. Only a step that the in-memory store alone runs answers null.
    /// </summary>
    private static TurnCommand? CommandOf(TurnOutcome unit, Message? rootOperator, Dictionary<InboxKey, ParkKeepReason>? kept,
        InlineParkWitness? inMemoryStart)
    {
        if (unit.Command is { } decided) return decided;
        if (unit.FoundationParkedJob is { } result) return new SaveParkedJobResult(result);
        if (unit.FoundationRootRefusedInput is { } refused) return new RefuseInput(refused);
        var publication = PublicationOf(unit);
        if (publication is not null && !unit.OpensPark)
            return unit.FoundationCatchUpFailed is { } failed ? new FailPublishedEvent(publication, failed.Attempts >= failed.Limit)
                : new DeliverPublishedEvent(publication, unit.FoundationCatchUpBefore!.Value);
        if (unit.Delete) return new DeleteActor(rootOperator);
        if (unit.Row is null)
        {
            // Only the in-memory store delivers events to a new wait in steps of their own. It reads no command for them.
            var catchesUp = unit.FoundationCatchUpStep is not null || unit.FoundationCatchUpFailed is not null;
            return catchesUp ? null : new SettleWithoutTurn(rootOperator);
        }
        if (unit.OpensPark || kept is { Count: > 0 }) return ParkOf(unit, kept, inMemoryStart, publication);
        if (rootOperator is not null) return new ApplyOperatorCommand(rootOperator);
        return unit.Expected is null ? new StartActor() : new ContinueActor();
    }

    private static ParkActor ParkOf(TurnOutcome unit, Dictionary<InboxKey, ParkKeepReason>? kept, InlineParkWitness? inMemoryStart,
        PublicationAttempt? publication)
    {
        var messages = unit.Consumed.Select(item => item.Message).Where(message => kept?.ContainsKey(message.InboxKey) == true).ToArray();
        bool IsReturned(Message message) => unit.OpensPark && OperatorEnvelope.IsOccurrence(message.InboxKey);
        return new([.. messages.Where(message => !IsReturned(message) && message.InboxKey != publication?.Key)])
        {
            Opens = unit.OpensPark,
            Reason = unit.FoundationKeep ?? ParkKeepReason.Consumed,
            Returned = [.. messages.Where(IsReturned)],
            Unpublished = publication is null ? null : new(unit.Consumed.Single(item => item.Message.InboxKey == publication.Key).Message, publication),
            InMemoryStart = inMemoryStart
        };
    }

    /// <summary>The attempt to deliver a published event that this turn made or gave up, if it did.</summary>
    private static PublicationAttempt? PublicationOf(TurnOutcome unit) => unit.FoundationPublicationSequence is not { } sequence ? null
        : unit.FoundationCatchUpFailed is { } failed ? new(failed.Key, sequence, failed.Attempts)
        : new(unit.FoundationCatchUpStep!.Value, sequence, unit.FoundationCatchUpExpected!.Value);

    private static InlineParkWitness? InlinePark(TurnOutcome unit, RootCreatorWitness? promotion, IReadOnlyDictionary<InboxKey, Delivery> held)
    {
        if (promotion is not InlineRootCreatorWitness creator || !unit.OpensPark || unit.Slot is not { } parked ||
            unit.Consumed.Count == 0 || unit.Consumed.Exists(delivery => delivery.Durable || delivery.Original is not null)) return null;
        if (parked.Row is null && unit.Consumed is [var initial] && unit.Sent.Count == 0 && ReferenceEquals(initial.Message, creator.Creator))
            return new(null, [new(initial.Message, Failed: true)]);
        if (!parked.Unwritten || parked.Row is null) return null;

        var inputs = new List<(long Order, InlineParkInput Input)>();
        inputs.AddRange(unit.Consumed.Select(delivery => (delivery.InboxOrder, new InlineParkInput(delivery.Message, Failed: true))));
        foreach (var message in unit.Sent)
        {
            if (held.GetValueOrDefault(message.InboxKey) is not { Durable: false, Original: null } delivery ||
                !ReferenceEquals(delivery.Message, message)) return null;
            inputs.Add((delivery.InboxOrder, new(message, Failed: false)));
        }
        return new(parked.Row, inputs.OrderBy(input => input.Order).Select(input => input.Input).ToArray());
    }

    private Dictionary<InboxKey, ParkKeepReason>? KeptInputs(TurnOutcome unit)
    {
        if (unit.FoundationKeep is not { } reason || unit.Row is not { } row || Has(Flaw.KeepConsumedMessages)) return null;
        return unit.Consumed.Where(item => item.Durable && !item.DiscardedInput &&
            item.Message.Target.Id == row.Id && item.Message.TargetCreation == row.Creation)
            .ToDictionary(item => item.Message.InboxKey, _ => reason);
    }

    private bool Has(Flaw flaw) => (flaws & flaw) != 0;
}
