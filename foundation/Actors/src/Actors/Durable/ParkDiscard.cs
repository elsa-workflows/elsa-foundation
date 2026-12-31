using Contract = Elsa.Actors.Core;
using Durable = Elsa.Actors.Durable;

namespace Elsa.Actors.Durable;

internal sealed partial class ActorAdapter
{
    private Elsa.Actors.Durable.TurnOutcome RefuseDuringResolution(Elsa.Actors.Durable.TurnInput input, Elsa.Actors.Durable.InstanceRow row)
    {
        var message = input.Taken[input.From].Message;
        var consume = row is { Status: not Elsa.Actors.Durable.InstanceStatus.Running, ParkRecovery: not null } &&
            message is { Kind: Contract.Kinds.Terminate, Operator: { Selection: null, DeleteTarget: null } };
        var refusal = consume
            ? new Elsa.Actors.Durable.TurnOutcome(input.Actor) { Consumed = [.. input.Taken], Status = row.Status }
            : Elsa.Actors.Durable.TurnOutcome.Refuse(input.Actor, row, input.Taken, "ResolutionOpen");
        if (row.Cascade is not null || !store.AuthorizesDrainingTerminate(row, message)) return refusal;
        var entries = Elsa.Actors.Durable.CascadeRegistry.From(row);
        if (entries.Count == 0) return refusal;

        refusal.Row = row with { Revision = checked(row.Revision + 1) };
        refusal.Expected = row.Revision;
        refusal.Revision = refusal.Row.Revision;
        return Elsa.Actors.Durable.CascadeProtocol.Open(refusal, entries);
    }

    private Elsa.Actors.Durable.TurnOutcome OpenDiscard(Elsa.Actors.Durable.TurnInput input)
    {
        var message = input.Taken[input.From].Message;
        if (input.Row is not { Status: Elsa.Actors.Durable.InstanceStatus.Faulted } row ||
            message.Operator?.Selection is not { } selection ||
            store.FoundationTurnHeader(row).Park is not { } park)
            return Elsa.Actors.Durable.TurnOutcome.Refuse(input.Actor, input.Row, input.Taken, "StaleSelection");
        var identity = store.FoundationIdentity(row.Id, row.Creation);
        if (!store.MatchesFoundationSelection(identity.Tenant, identity.Reference, selection))
            return Elsa.Actors.Durable.TurnOutcome.Refuse(input.Actor, row, input.Taken, "StaleSelection");

        var expiry = store.FoundationExpiry(row);
        var outcome = BeginClear(input, row, park, expiry, Elsa.Actors.Durable.ParkClearKind.Discard);
        if (expiry?.Armed is { } armed) outcome.Cancelled.Add(armed);
        outcome.ReplyTo(input.Taken[input.From], "started");
        return outcome;
    }

    private Elsa.Actors.Durable.TurnOutcome OpenParkTerminate(Elsa.Actors.Durable.TurnInput input, Elsa.Actors.Durable.InstanceRow row, FoundationParkMark park)
    {
        var message = input.Taken[input.From].Message;
        if (!store.AuthorizesDrainingTerminate(row, message))
            return Elsa.Actors.Durable.TurnOutcome.Refuse(input.Actor, row, input.Taken, message.Operator is null ? "ResolutionUnavailable" : "StaleSelection");

        var expiry = store.FoundationExpiry(row);
        var outcome = BeginClear(input, row, park, expiry, Elsa.Actors.Durable.ParkClearKind.Terminate);
        if ((row.ParkRecovery?.Control ?? expiry?.Armed) is { } recalled) outcome.Cancelled.Add(recalled);
        outcome.Unsubscribe = true;
        outcome.FoundationWithholds = true;
        outcome.Journal = Elsa.Actors.Durable.InMemoryStore.InterruptedRecoverJournal(row.ParkRecovery);
        outcome.ReplyTo(input.Taken[input.From], "started");
        return Elsa.Actors.Durable.CascadeProtocol.Open(outcome, Elsa.Actors.Durable.CascadeRegistry.From(row));
    }

    private Elsa.Actors.Durable.TurnOutcome OpenParkDelete(Elsa.Actors.Durable.TurnInput input, Elsa.Actors.Durable.InstanceRow row, Elsa.Actors.Durable.InMemoryStore.ActorCheckpoint checkpoint)
    {
        var delivery = input.Taken[input.From];
        var header = Header(checkpoint);
        var protection = DeletionRefusal(header, row.State, input.Services.Now);
        if (protection is not null)
            return Elsa.Actors.Durable.TurnOutcome.Refuse(input.Actor, row, input.Taken, protection);

        var expiry = store.FoundationExpiry(row);
        var outcome = BeginClear(input, row, checkpoint.Park!, expiry, Elsa.Actors.Durable.ParkClearKind.Delete);
        if (expiry?.Armed is { } armed) outcome.Cancelled.Add(armed);
        outcome.ReplyTo(delivery, "started");
        return outcome;
    }

    private Elsa.Actors.Durable.TurnOutcome TakeOverParkClear(Elsa.Actors.Durable.TurnInput input, Elsa.Actors.Durable.InstanceRow row, string selection)
    {
        var drain = row.ParkDiscard!;
        if (drain.DeletesAtComplete)
            return Elsa.Actors.Durable.TurnOutcome.Refuse(input.Actor, row, input.Taken, "InProgress", drain.DeleteOperation);
        var protection = DeletionRefusal(Header(store.FoundationTurnHeader(row)), row.State, input.Services.Now);
        if (protection is not null)
            return Elsa.Actors.Durable.TurnOutcome.Refuse(input.Actor, row, input.Taken, protection);

        var delivery = input.Taken[input.From];
        var attached = drain with { Deletion = new(delivery.Message.Id, selection) };
        var outcome = ParkCheckpoint(input, row, row with { ParkDiscard = attached });
        outcome.ReplyTo(delivery, "started");
        return outcome;
    }

    private string? DeletionRefusal(Contract.ActorHeader header, string state, long now)
    {
        var handler = roots is null ? actor : RootActor(header.Type);
        if (handler is null) return "ProtectionUnavailable";
        try { return handler.ProtectsDeletion(header, state, now) ? "Protected" : null; }
        catch (Exception) { return "ProtectionUnavailable"; }
    }

    private Elsa.Actors.Durable.TurnOutcome ExpirePark(Elsa.Actors.Durable.TurnInput input)
    {
        var message = input.Taken[input.From].Message;
        if (input.Row is not { Status: Elsa.Actors.Durable.InstanceStatus.Faulted, ParkDiscard: null } row ||
            store.FoundationTurnHeader(row).Park is not { } park ||
            store.FoundationExpiry(row) is not { } expiry)
            return Elsa.Actors.Durable.TurnOutcome.Refuse(input.Actor, input.Row, input.Taken, "InvalidControl");

        var envelope = Elsa.Actors.Durable.ParkDrainEnvelope.For(row, park);
        if (!envelope.MatchesExpiry(message, row, expiry))
            return Elsa.Actors.Durable.TurnOutcome.Refuse(input.Actor, row, input.Taken, "InvalidControl");
        if (input.Services.Now >= expiry.At)
            return BeginClear(input, row, park, expiry, Elsa.Actors.Durable.ParkClearKind.Expiry);

        var early = ParkCheckpoint(input, row, row);
        early.Sent.Add(envelope.Issue(row, checked(expiry.Serial + 1), expiryAt: expiry.At));
        return early;
    }

    private static Elsa.Actors.Durable.TurnOutcome BeginClear(Elsa.Actors.Durable.TurnInput input, Elsa.Actors.Durable.InstanceRow row,
        FoundationParkMark park, Elsa.Actors.Durable.ParkExpiry? expiry, Elsa.Actors.Durable.ParkClearKind kind)
    {
        var next = row with
        {
            ParkResolutionGeneration = checked(row.ParkResolutionGeneration + 1),
            ParkRecovery = null, ParkCohort = null
        };
        return AdvanceClear(input, row, next, park, input.Taken[input.From].Message.Id, null, 0,
            checked((row.ParkRecovery?.Serial ?? expiry?.Serial ?? 0) + 1), kind,
            kind == Elsa.Actors.Durable.ParkClearKind.Terminate && input.Taken[input.From].Message.Operator?.DeleteTarget is not null);
    }

    private Elsa.Actors.Durable.TurnOutcome ContinueDiscard(Elsa.Actors.Durable.TurnInput input)
    {
        var message = input.Taken[input.From].Message;
        if (input.Row is not { ParkDiscard: { } drain } row ||
            store.FoundationTurnHeader(row).Park is not { } park ||
            !Elsa.Actors.Durable.ParkDrainEnvelope.For(row, park).Matches(message, row, drain.Control))
            return Elsa.Actors.Durable.TurnOutcome.Refuse(input.Actor, input.Row, input.Taken, "InvalidControl");

        var page = store.ReadFoundationKeptPage(new(row.Id, row.Creation), park, drain.Cursor);
        if (page is null)
            return Elsa.Actors.Durable.TurnOutcome.Refuse(input.Actor, row, input.Taken, "InvalidControl");
        if (page.Count > 0)
            return AdvanceClear(input, row, row, park, drain.Operation, page, checked(drain.Cleared + page.Count), checked(drain.Serial + 1), drain.Kind, drain.ThenDelete, drain.Deletion);

        var completed = row with { ParkDiscard = null, ParkDiscarded = true, ParkTimerDispositions = null, ParkRestartedJobs = null };
        if (drain.Kind == Elsa.Actors.Durable.ParkClearKind.Terminate)
            completed = completed with { Status = Elsa.Actors.Durable.InstanceStatus.Cancelled, Suspended = false };
        var outcome = ParkCheckpoint(input, row, completed);
        if (drain.DeletesAtComplete)
        {
            if (outcome.Row!.Parent is not null) outcome.Sent.Add(Notice(outcome.Row, null, final: true));
            var retire = DeletionRefusal(Header(store.FoundationTurnHeader(row)), row.State, input.Services.Now) is null;
            outcome.Journal = Elsa.Actors.Durable.InMemoryStore.ParkDeleteJournal(retire, drain);
            if (retire)
            {
                var source = row with { Status = completed.Status };
                outcome.Row = Elsa.Actors.Durable.CreationProtocol.Retire(source, Elsa.Actors.Durable.CascadeRegistry.ForRetirement(source));
                outcome.Delete = outcome.Unsubscribe = true;
            }
            return outcome;
        }
        var resolution = Elsa.Actors.Durable.InMemoryStore.ParkClearOutcome(drain.Kind);
        outcome.Journal = Elsa.Actors.Durable.Json.Write(new { Outcome = resolution, drain.Operation, drain.Cleared });
        if (outcome.Row!.Parent is not null)
            outcome.Sent.Add(Notice(outcome.Row, null, final: true));
        return outcome;
    }

    private static Elsa.Actors.Durable.TurnOutcome AdvanceClear(Elsa.Actors.Durable.TurnInput input, Elsa.Actors.Durable.InstanceRow row,
        Elsa.Actors.Durable.InstanceRow next, FoundationParkMark park, string operation, IReadOnlyList<Elsa.Actors.Durable.ParkPageRow>? page,
        long cleared, long serial, Elsa.Actors.Durable.ParkClearKind kind, bool thenDelete, Elsa.Actors.Durable.ParkDrainDeletion? deletion = null)
    {
        var control = Elsa.Actors.Durable.ParkDrainEnvelope.For(next, park).Issue(next, serial);
        var drain = new Elsa.Actors.Durable.ParkDiscardDrain(operation, page is null ? null : page[^1].Cursor, cleared, serial, control.InboxKey)
        {
            Kind = kind, ThenDelete = thenDelete, Deletion = deletion
        };
        var outcome = ParkCheckpoint(input, row, next with { ParkDiscard = drain });
        outcome.Sent.Add(control);
        if (page is not null)
            outcome.FoundationParkClear = new(park, page);
        return outcome;
    }

    private static Elsa.Actors.Durable.TurnOutcome ParkCheckpoint(Elsa.Actors.Durable.TurnInput input, Elsa.Actors.Durable.InstanceRow row,
        Elsa.Actors.Durable.InstanceRow next)
    {
        var revision = checked(row.Revision + 1);
        return new(row.Id)
        {
            Row = next with { Revision = revision }, Expected = row.Revision, Revision = revision, Status = next.Status,
            Consumed = [.. input.Taken]
        };
    }
}
