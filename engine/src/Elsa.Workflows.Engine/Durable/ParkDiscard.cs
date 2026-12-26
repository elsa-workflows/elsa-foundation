using Contract = Elsa.Workflows.Engine.Contracts;
using Durable = Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Durable;

internal sealed partial class ActorAdapter
{
    private Elsa.Workflows.Engine.Durable.TurnOutcome RefuseDuringResolution(Elsa.Workflows.Engine.Durable.TurnInput input, Elsa.Workflows.Engine.Durable.InstanceRow row)
    {
        var message = input.Taken[input.From].Message;
        var consume = row is { Status: not Elsa.Workflows.Engine.Durable.InstanceStatus.Running, ParkRecovery: not null } &&
            message is { Kind: Contract.Kinds.Terminate, Operator: { Selection: null, DeleteTarget: null } };
        var refusal = consume
            ? new Elsa.Workflows.Engine.Durable.TurnOutcome(input.Actor) { Consumed = [.. input.Taken], Status = row.Status }
            : Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, row, input.Taken, "ResolutionOpen");
        if (row.Cascade is not null || !store.AuthorizesDrainingTerminate(row, message)) return refusal;
        var entries = Elsa.Workflows.Engine.Durable.CascadeRegistry.From(row);
        if (entries.Count == 0) return refusal;

        refusal.Row = row with { Revision = checked(row.Revision + 1) };
        refusal.Expected = row.Revision;
        refusal.Revision = refusal.Row.Revision;
        return Elsa.Workflows.Engine.Durable.CascadeProtocol.Open(refusal, entries);
    }

    private Elsa.Workflows.Engine.Durable.TurnOutcome OpenDiscard(Elsa.Workflows.Engine.Durable.TurnInput input)
    {
        var message = input.Taken[input.From].Message;
        if (input.Row is not { Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Faulted } row ||
            message.Operator?.Selection is not { } selection ||
            store.FoundationTurnHeader(row).Park is not { } park)
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, input.Row, input.Taken, "StaleSelection");
        var identity = store.FoundationIdentity(row.Id, row.Creation);
        if (!store.MatchesFoundationSelection(identity.Tenant, identity.Reference, selection))
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, row, input.Taken, "StaleSelection");

        var expiry = store.FoundationExpiry(row);
        var outcome = BeginClear(input, row, park, expiry, Elsa.Workflows.Engine.Durable.ParkClearKind.Discard);
        if (expiry?.Armed is { } armed) outcome.Cancelled.Add(armed);
        outcome.ReplyTo(input.Taken[input.From], "started");
        return outcome;
    }

    private Elsa.Workflows.Engine.Durable.TurnOutcome OpenParkTerminate(Elsa.Workflows.Engine.Durable.TurnInput input, Elsa.Workflows.Engine.Durable.InstanceRow row, Elsa.Workflows.Engine.Durable.InMemoryStore.FoundationParkMark park)
    {
        var message = input.Taken[input.From].Message;
        if (!store.AuthorizesDrainingTerminate(row, message))
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, row, input.Taken, message.Operator is null ? "ResolutionUnavailable" : "StaleSelection");

        var expiry = store.FoundationExpiry(row);
        var outcome = BeginClear(input, row, park, expiry, Elsa.Workflows.Engine.Durable.ParkClearKind.Terminate);
        if ((row.ParkRecovery?.Control ?? expiry?.Armed) is { } recalled) outcome.Cancelled.Add(recalled);
        outcome.Unsubscribe = true;
        outcome.FoundationWithholds = true;
        outcome.Journal = Elsa.Workflows.Engine.Durable.InMemoryStore.InterruptedRecoverJournal(row.ParkRecovery);
        outcome.ReplyTo(input.Taken[input.From], "started");
        return Elsa.Workflows.Engine.Durable.CascadeProtocol.Open(outcome, Elsa.Workflows.Engine.Durable.CascadeRegistry.From(row));
    }

    private Elsa.Workflows.Engine.Durable.TurnOutcome OpenParkDelete(Elsa.Workflows.Engine.Durable.TurnInput input, Elsa.Workflows.Engine.Durable.InstanceRow row, Elsa.Workflows.Engine.Durable.InMemoryStore.ActorCheckpoint checkpoint)
    {
        var delivery = input.Taken[input.From];
        var header = Header(checkpoint);
        var protection = DeletionRefusal(header, row.State, input.Services.Now);
        if (protection is not null)
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, row, input.Taken, protection);

        var expiry = store.FoundationExpiry(row);
        var outcome = BeginClear(input, row, checkpoint.Park!, expiry, Elsa.Workflows.Engine.Durable.ParkClearKind.Delete);
        if (expiry?.Armed is { } armed) outcome.Cancelled.Add(armed);
        outcome.ReplyTo(delivery, "started");
        return outcome;
    }

    private Elsa.Workflows.Engine.Durable.TurnOutcome TakeOverParkClear(Elsa.Workflows.Engine.Durable.TurnInput input, Elsa.Workflows.Engine.Durable.InstanceRow row, string selection)
    {
        var drain = row.ParkDiscard!;
        if (drain.DeletesAtComplete)
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, row, input.Taken, "InProgress", drain.DeleteOperation);
        var protection = DeletionRefusal(Header(store.FoundationTurnHeader(row)), row.State, input.Services.Now);
        if (protection is not null)
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, row, input.Taken, protection);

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

    private Elsa.Workflows.Engine.Durable.TurnOutcome ExpirePark(Elsa.Workflows.Engine.Durable.TurnInput input)
    {
        var message = input.Taken[input.From].Message;
        if (input.Row is not { Status: Elsa.Workflows.Engine.Durable.InstanceStatus.Faulted, ParkDiscard: null } row ||
            store.FoundationTurnHeader(row).Park is not { } park ||
            store.FoundationExpiry(row) is not { } expiry)
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, input.Row, input.Taken, "InvalidControl");

        var envelope = Elsa.Workflows.Engine.Durable.ParkDrainEnvelope.For(row, park);
        if (!envelope.MatchesExpiry(message, row, expiry))
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, row, input.Taken, "InvalidControl");
        if (input.Services.Now >= expiry.At)
            return BeginClear(input, row, park, expiry, Elsa.Workflows.Engine.Durable.ParkClearKind.Expiry);

        var early = ParkCheckpoint(input, row, row);
        early.Sent.Add(envelope.Issue(row, checked(expiry.Serial + 1), expiryAt: expiry.At));
        return early;
    }

    private static Elsa.Workflows.Engine.Durable.TurnOutcome BeginClear(Elsa.Workflows.Engine.Durable.TurnInput input, Elsa.Workflows.Engine.Durable.InstanceRow row,
        Elsa.Workflows.Engine.Durable.InMemoryStore.FoundationParkMark park, Elsa.Workflows.Engine.Durable.ParkExpiry? expiry, Elsa.Workflows.Engine.Durable.ParkClearKind kind)
    {
        var next = row with
        {
            ParkResolutionGeneration = checked(row.ParkResolutionGeneration + 1),
            ParkRecovery = null, ParkCohort = null
        };
        return AdvanceClear(input, row, next, park, input.Taken[input.From].Message.Id, null, 0,
            checked((row.ParkRecovery?.Serial ?? expiry?.Serial ?? 0) + 1), kind,
            kind == Elsa.Workflows.Engine.Durable.ParkClearKind.Terminate && input.Taken[input.From].Message.Operator?.DeleteTarget is not null);
    }

    private Elsa.Workflows.Engine.Durable.TurnOutcome ContinueDiscard(Elsa.Workflows.Engine.Durable.TurnInput input)
    {
        var message = input.Taken[input.From].Message;
        if (input.Row is not { ParkDiscard: { } drain } row ||
            store.FoundationTurnHeader(row).Park is not { } park ||
            !Elsa.Workflows.Engine.Durable.ParkDrainEnvelope.For(row, park).Matches(message, row, drain.Control))
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, input.Row, input.Taken, "InvalidControl");

        var page = store.ReadFoundationKeptPage(new(row.Id, row.Creation), park, drain.Cursor);
        if (page is null)
            return Elsa.Workflows.Engine.Durable.CreationProtocol.Refuse(input.Actor, row, input.Taken, "InvalidControl");
        if (page.Count > 0)
            return AdvanceClear(input, row, row, park, drain.Operation, page, checked(drain.Cleared + page.Count), checked(drain.Serial + 1), drain.Kind, drain.ThenDelete, drain.Deletion);

        var completed = row with { ParkDiscard = null, ParkDiscarded = true, ParkTimerDispositions = null, ParkRestartedJobs = null };
        if (drain.Kind == Elsa.Workflows.Engine.Durable.ParkClearKind.Terminate)
            completed = completed with { Status = Elsa.Workflows.Engine.Durable.InstanceStatus.Cancelled, Suspended = false };
        var outcome = ParkCheckpoint(input, row, completed);
        if (drain.DeletesAtComplete)
        {
            if (outcome.Row!.Parent is not null) outcome.Sent.Add(Notice(outcome.Row, null, final: true));
            var retire = DeletionRefusal(Header(store.FoundationTurnHeader(row)), row.State, input.Services.Now) is null;
            outcome.Journal = Elsa.Workflows.Engine.Durable.InMemoryStore.ParkDeleteJournal(retire, drain);
            if (retire)
            {
                var source = row with { Status = completed.Status };
                outcome.Row = Elsa.Workflows.Engine.Durable.CreationProtocol.Retire(source, Elsa.Workflows.Engine.Durable.CascadeRegistry.ForRetirement(source));
                outcome.Delete = outcome.Unsubscribe = true;
            }
            return outcome;
        }
        var resolution = Elsa.Workflows.Engine.Durable.InMemoryStore.ParkClearOutcome(drain.Kind);
        outcome.Journal = Elsa.Workflows.Engine.Durable.Json.Write(new { Outcome = resolution, drain.Operation, drain.Cleared });
        if (outcome.Row!.Parent is not null)
            outcome.Sent.Add(Notice(outcome.Row, null, final: true));
        return outcome;
    }

    private static Elsa.Workflows.Engine.Durable.TurnOutcome AdvanceClear(Elsa.Workflows.Engine.Durable.TurnInput input, Elsa.Workflows.Engine.Durable.InstanceRow row,
        Elsa.Workflows.Engine.Durable.InstanceRow next, Elsa.Workflows.Engine.Durable.InMemoryStore.FoundationParkMark park, string operation, IReadOnlyList<Elsa.Workflows.Engine.Durable.ParkPageRow>? page,
        long cleared, long serial, Elsa.Workflows.Engine.Durable.ParkClearKind kind, bool thenDelete, Elsa.Workflows.Engine.Durable.ParkDrainDeletion? deletion = null)
    {
        var control = Elsa.Workflows.Engine.Durable.ParkDrainEnvelope.For(next, park).Issue(next, serial);
        var drain = new Elsa.Workflows.Engine.Durable.ParkDiscardDrain(operation, page is null ? null : page[^1].Cursor, cleared, serial, control.InboxKey)
        {
            Kind = kind, ThenDelete = thenDelete, Deletion = deletion
        };
        var outcome = ParkCheckpoint(input, row, next with { ParkDiscard = drain });
        outcome.Sent.Add(control);
        if (page is not null)
            outcome.FoundationParkClear = new(park, page);
        return outcome;
    }

    private static Elsa.Workflows.Engine.Durable.TurnOutcome ParkCheckpoint(Elsa.Workflows.Engine.Durable.TurnInput input, Elsa.Workflows.Engine.Durable.InstanceRow row,
        Elsa.Workflows.Engine.Durable.InstanceRow next)
    {
        var revision = checked(row.Revision + 1);
        return new(row.Id)
        {
            Row = next with { Revision = revision }, Expected = row.Revision, Revision = revision, Status = next.Status,
            Consumed = [.. input.Taken]
        };
    }
}
