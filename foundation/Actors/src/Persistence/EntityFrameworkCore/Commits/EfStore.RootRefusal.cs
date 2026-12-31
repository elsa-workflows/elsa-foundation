using Microsoft.EntityFrameworkCore;
using RootBirthEntity = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.RootBirthEntity;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    /// <summary>Refuses one message without a turn, for example the start of a workflow that no host can run.</summary>
    private sealed record RefusedRootInput(WorkerRoot Root, Message Refused) : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken token)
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

        private Message Decode(ActorDb db, MessageEntity row) => Refused.InboxKey.Scope == 0
            ? CreatorRows.Decode(row) with { FoundationRootBinding = (Root.Actor, Root.Tenant, Root.Reference) }
            : InboxRows.Decode(db, row, Root.Reference, issuer: null);
    }
}
