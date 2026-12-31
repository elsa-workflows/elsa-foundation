using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Microsoft.EntityFrameworkCore;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Exercises sampling and fenced publication on the installed owner store.</summary>
public static class DueBacklogChecks
{
    public static async Task RunAsync(ActorDb db, IWorkerStore store, bool server, CancellationToken token)
    {
        var backlog = (IDueBacklogStore)store;
        Check.That(backlog.MeasuresDueBacklog, "the owned root exposes due-backlog measurements");
        StoredMessage[] rows = [Row(1, 0), Row(2, 0), Row(3, 0, due: long.MaxValue), Row(4, 0, done: true), Row(5, 1)];
        if (server) foreach (var row in rows) row.Seq = 0; // The server numbers them.
        await using (var write = EngineDialect.For(db).Open(db))
        {
            write.AddRange(rows);
            await write.SaveChangesAsync(token);
        }
        Check.That(await backlog.CountDueBacklogAsync(0, 1, token) == 1 &&
            await backlog.CountDueBacklogAsync(0, 10, token) == 2 &&
            await backlog.CountDueBacklogAsync(1, 10, token) == 1,
            "the capped count checks the partition, clock and pending status");

        var lease = TimeSpan.FromSeconds(30);
        var owned = await store.TakeAsync([0, 1], "pressure-sampler", lease, token);
        Check.That(owned.Taken.Count == 2, "the worker takes both fences");
        var sampler = new BacklogSampling(backlog, new(1, 1, TimeSpan.FromSeconds(1), TimeSpan.Zero));
        await sampler.ReadAsync(owned.Taken, owned.Now, token);
        var estimates = sampler.ForCommit(owned.Taken);
        Check.That(estimates is not null && estimates[0] == 2 && estimates[1] == 1,
            "the owner samples both partitions for its actual epoch");
        var batch = CommitBatch.Owned(owned.Taken, lease, false, [], [], []) with { DueBacklog = estimates };
        Check.That((await store.CommitAsync(batch, token)).Landed &&
            await backlog.ReadPublishedDueBacklogAsync(0, token) == 2 &&
            await backlog.ReadPublishedDueBacklogAsync(1, token) == 1,
            "one pressure-only fenced commit publishes both estimates");

        var staleFences = new[] { owned.Taken[0], owned.Taken[1] with { Position = owned.Taken[1].Position + 1 } };
        var stale = CommitBatch.Owned(staleFences, lease, false, [], [], []) with { DueBacklog = new Dictionary<int, int> { [0] = 9 } };
        Check.That(!(await store.CommitAsync(stale, token)).Landed &&
            await backlog.ReadPublishedDueBacklogAsync(0, token) == 2,
            "a stale sibling fence rolls back the other partition's write");

        await db.Messages.Where(row => row.Partition == 0 && row.Due == 0).ExecuteUpdateAsync(set => set.SetProperty(row => row.Done, true), token);
        await store.ReleaseAsync(owned.Taken, token);
        var successor = await store.TakeAsync([0, 1], "next-sampler", lease, token);
        Check.That(successor.Taken.Count == 2 && successor.Taken[0].Epoch > owned.Taken[0].Epoch &&
            successor.Taken[0].Position == owned.Taken[0].Position,
            "the successor owns a new epoch");
        var expired = batch with { DueBacklog = new Dictionary<int, int> { [0] = 9 } };
        Check.That(!(await store.CommitAsync(expired, token)).Landed && await backlog.ReadPublishedDueBacklogAsync(0, token) == 2,
            "the old owner cannot publish at the same position after takeover");
        await sampler.ReadAsync(successor.Taken, successor.Now, token);
        var reduced = sampler.ForCommit(successor.Taken);
        Check.That(reduced is { Count: 1 } && reduced[0] == 0 &&
            sampler.PressureFences(successor.Taken, successor.Now).SequenceEqual([successor.Taken[0]]),
            "the new epoch detects relief against the inherited estimate");
        var relief = CommitBatch.Owned(successor.Taken, lease, false, [], [], []) with { DueBacklog = reduced };
        Check.That((await store.CommitAsync(relief, token)).Landed &&
            await backlog.ReadPublishedDueBacklogAsync(0, token) == 0 &&
            await backlog.ReadPublishedDueBacklogAsync(1, token) == 1,
            "partial relief leaves the other estimate intact");

        await db.Messages.Where(row => row.Partition == 1).ExecuteUpdateAsync(set => set.SetProperty(row => row.Done, true), token);
        var one = successor.Taken[1];
        var single = new CommitBatch(one.Partition, one.Epoch, one.Position, lease, false, [], [], [])
            { DueBacklog = new Dictionary<int, int> { [one.Partition] = await backlog.CountDueBacklogAsync(one.Partition, 10, token) } };
        Check.That((await store.CommitAsync(single, token)).Landed && await backlog.ReadPublishedDueBacklogAsync(1, token) == 0,
            "the single-row fence also publishes relief");
    }

    /// <summary>A store that no owner is bound to measures nothing, and refuses each read instead of answering.</summary>
    public static async Task RefusesWithoutOwnerAsync(IWorkerStore store, CancellationToken token)
    {
        var backlog = (IDueBacklogStore)store;
        Check.That(!backlog.MeasuresDueBacklog, "a store without an owner does not measure due backlog");
        Check.That(await RefusesAsync(async () => await backlog.ReadPublishedDueBacklogAsync(0, token)),
            "a store without an owner refuses the published figure");
        Check.That(await RefusesAsync(async () => await backlog.CountDueBacklogAsync(0, 1, token)),
            "a store without an owner refuses the count");
        Check.That(await RefusesAsync(async () => await backlog.SampleDueBacklogAsync([new(0, true)], 1, token)),
            "a store without an owner refuses the sample");
    }

    private static async Task<bool> RefusesAsync(Func<Task> read)
    {
        try
        {
            await read();
            return false;
        }
        catch (NotSupportedException) { return true; }
    }

    private static StoredMessage Row(int sequence, int partition, long due = 0, bool done = false) => new()
    {
        Id = "depth-" + sequence, Seq = sequence, Partition = partition, Target = partition + "/depth", Kind = "depth",
        Due = due, Done = done
    };
}
