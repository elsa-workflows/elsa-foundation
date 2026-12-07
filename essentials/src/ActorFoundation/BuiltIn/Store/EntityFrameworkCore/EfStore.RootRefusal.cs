using Kernel.Durable;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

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

    private sealed record RefusedRootInput(WorkerRoot Root, Message Refused) : QualifiedRootCheckpoint(0)
    {
        internal uint? PostgresMarker { get; init; }

        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            var sqlite = db.UsesSqliteRootRuntime;
            if (!db.UsesRootScheduleInventory || !sqlite && (PostgresMarker is null || !db.Database.IsNpgsql()))
                return false;
            var statements = RootRefusalStatements.For(db);
            var key = Refused.InboxKey;
            var row = await statements.ReadRefusedAsync(db, Root, key, PostgresMarker, token);
            if (row is null) return false;
            var envelope = key.Scope == 0
                ? statements.DecodeCreator(row, db.UsesRootChildren) with { FoundationRootBinding = (Root.Actor, Root.Tenant, Root.Reference) }
                : DecodeRootInput(db, row, Root.Reference, issue: null);
            if (envelope != Refused) return false;
            return await statements.SettleAsync(db, Root, key, PostgresMarker, keep: row.KeepUntil is not null, token) == 1;
        }
    }
}
