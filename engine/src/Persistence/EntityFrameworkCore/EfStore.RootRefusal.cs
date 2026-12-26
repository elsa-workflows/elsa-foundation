using Elsa.Workflows.Engine.Durable;
using Microsoft.EntityFrameworkCore;
using RootBirthEntity = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.RootBirthEntity;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    private static PreparedRoot PrepareRootRefusal(WorkerRoot root, TurnCommit turn, Message refusal)
    {
        var key = refusal.InboxKey;
        var disposition = new TurnCommit(root.Actor, null, null, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed,
            turn.Unsubscribed, null, Held: turn.Held)
            { FoundationRootRefusedInput = refusal };
        var consumes = turn.Consumed is [var consumed] && consumed == key && turn.Done.Count == 0;
        var marksDone = turn.Done is [var done] && done == key && turn.Consumed.Count == 0;
        var matches = key.Scope switch
        {
            0 => consumes && refusal.FoundationRootBinding == (root.Actor, root.Tenant, root.Reference),
            InboxKey.FoundationOccurrenceScope => (consumes || marksDone) && refusal is { Operator: null, Start: null },
            _ => false
        };
        // A no-turn disposition may only settle the one witnessed physical envelope.
        if (turn != disposition || !matches || key.Match is not null || !root.Owns(key) ||
            refusal.Target.Id != root.Actor || refusal.Target.Partition != root.Partition || refusal.TargetCreation != 1 ||
            turn.Sent.Count != 0 || turn.Subscribed.Count != 0 || turn.Unsubscribed.Count != 0 || turn.Held is { Count: > 0 })
            throw RootShape();
        return new(null, new RefusedRootInput(root, refusal));
    }

    /// <summary>Refuses one message without a turn, for example the start of a workflow that no host can run.</summary>
    private sealed record RefusedRootInput(WorkerRoot Root, Message Refused) : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(EngineDb db, CancellationToken token)
        {
            await using var engine = EngineDialect.For(db).Open(db);
            var key = Refused.InboxKey;
            var births = engine.Set<RootBirthEntity>().Where(birth => birth.Tenant == Root.Tenant && birth.Reference == Root.Reference &&
                birth.Actor == Root.Actor && birth.Partition == Root.Partition && birth.Creation == 1 && birth.Fingerprint == Root.Fingerprint);
            var messages = engine.Set<StoredMessage>().Where(row => row.Id == key.Id && row.InboxScope == key.Scope && row.Target == Root.Actor &&
                row.Partition == Root.Partition && !row.Done && row.EventMatch == null && row.Due <= db.FencedAt);
            // A start can only be refused while the workflow does not exist yet.
            messages = key.Scope == 0
                ? messages.Where(row => births.Any(birth => birth.Creator == row.Id) && !engine.Set<StoredActor>().Any(actor => actor.Id == row.Target))
                : messages.Where(row => births.Any());
            if (await messages.SingleOrDefaultAsync(token) is not { } row || Decode(db, WorkflowInbox.ToEngine(row)) != Refused) return false;
            WorkflowInbox.Settle(engine, row);
            try { await engine.SaveChangesAsync(token); }
            catch (DbUpdateConcurrencyException) { return false; }
            return true;
        }

        private Message Decode(EngineDb db, MessageEntity row) => Refused.InboxKey.Scope == 0
            ? CreatorRows.Decode(row, children: true) with { FoundationRootBinding = (Root.Actor, Root.Tenant, Root.Reference) }
            : DecodeRootInput(db, row, Root.Reference, issue: null);
    }
}
