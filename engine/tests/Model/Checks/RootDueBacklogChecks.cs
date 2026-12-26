using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class RootDueBacklogChecks
{
    internal static async Task<int> RunAsync(bool server, bool inBatch)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;
        var directory = Directory.CreateTempSubdirectory("root-due-backlog-");
        try
        {
            var builder = new DbContextOptionsBuilder<EngineDb>();
            if (server)
                builder.UseServer(ServerDatabase.Connection);
            else
            {
                builder.UseSqlite(new SqliteConnectionStringBuilder
                {
                    DataSource = Path.Combine(directory.FullName, "backlog.db"), Pooling = false
                }.ToString());
            }

            RootPublicEventHost host = new("backlog");
            EngineDb Open() => new EngineDb(builder.Options, host);
            await using var db = Open();
            var store = new EfStore(Open, inBatch);
            if (server) Check(await ServerDatabase.IsEmptyAsync(db, token), "the fixture is empty");
            await ProductStore.PrepareAsync(db, token, partitions: 2);

            await store.PrepareOwnerAsync(token);
            if (server) store.BindWorkerNode();
            else store.BindWorkerNode();
            IDueBacklogStore backlog = store;
            Check(backlog.MeasuresDueBacklog, "the owned root exposes due-backlog measurements");
            StoredMessage[] rows = [Row(1, 0), Row(2, 0), Row(3, 0, due: long.MaxValue), Row(4, 0, done: true), Row(5, 1)];
            if (server) foreach (var row in rows) row.Seq = 0; // The server numbers them.
            await using (var write = EngineDialect.For(db).Open(db))
            {
                write.AddRange(rows);
                await write.SaveChangesAsync(token);
            }
            Check(await backlog.CountDueBacklogAsync(0, 1, token) == 1 &&
                await backlog.CountDueBacklogAsync(0, 10, token) == 2 &&
                await backlog.CountDueBacklogAsync(1, 10, token) == 1,
                "the capped count checks the partition, clock and pending status");

            var lease = TimeSpan.FromSeconds(30);
            var owned = await store.TakeAsync([0, 1], "pressure-sampler", lease, token);
            Check(owned.Taken.Count == 2, "the worker takes both fences");
            var sampler = new BacklogSampling(backlog, new(1, 1, TimeSpan.FromSeconds(1), TimeSpan.Zero));
            await sampler.ReadAsync(owned.Taken, owned.Now, token);
            var estimates = sampler.ForCommit(owned.Taken);
            Check(estimates is not null && estimates[0] == 2 && estimates[1] == 1,
                "the owner samples both partitions for its actual epoch");
            var batch = CommitBatch.Owned(owned.Taken, lease, false, [], [], []) with { DueBacklog = estimates };
            Check((await store.CommitAsync(batch, token)).Landed &&
                await backlog.ReadPublishedDueBacklogAsync(0, token) == 2 &&
                await backlog.ReadPublishedDueBacklogAsync(1, token) == 1,
                "one pressure-only fenced commit publishes both estimates");

            var staleFences = new[] { owned.Taken[0], owned.Taken[1] with { Position = owned.Taken[1].Position + 1 } };
            var stale = CommitBatch.Owned(staleFences, lease, false, [], [], []) with { DueBacklog = new Dictionary<int, int> { [0] = 9 } };
            Check(!(await store.CommitAsync(stale, token)).Landed &&
                await backlog.ReadPublishedDueBacklogAsync(0, token) == 2,
                "a stale sibling fence rolls back the other partition's write");

            await db.Messages.Where(row => row.Partition == 0 && row.Due == 0).ExecuteUpdateAsync(set => set.SetProperty(row => row.Done, true), token);
            await store.ReleaseAsync(owned.Taken, token);
            var successor = await store.TakeAsync([0, 1], "next-sampler", lease, token);
            Check(successor.Taken.Count == 2 && successor.Taken[0].Epoch > owned.Taken[0].Epoch &&
                successor.Taken[0].Position == owned.Taken[0].Position,
                "the successor owns a new epoch");
            var expired = batch with { DueBacklog = new Dictionary<int, int> { [0] = 9 } };
            Check(!(await store.CommitAsync(expired, token)).Landed && await backlog.ReadPublishedDueBacklogAsync(0, token) == 2,
                "the old owner cannot publish at the same position after takeover");
            await sampler.ReadAsync(successor.Taken, successor.Now, token);
            var reduced = sampler.ForCommit(successor.Taken);
            Check(reduced is { Count: 1 } && reduced[0] == 0 &&
                sampler.PressureFences(successor.Taken, successor.Now).SequenceEqual([successor.Taken[0]]),
                "the new epoch detects relief against the inherited estimate");
            var relief = CommitBatch.Owned(successor.Taken, lease, false, [], [], []) with { DueBacklog = reduced };
            Check((await store.CommitAsync(relief, token)).Landed &&
                await backlog.ReadPublishedDueBacklogAsync(0, token) == 0 &&
                await backlog.ReadPublishedDueBacklogAsync(1, token) == 1,
                "partial relief leaves the other estimate intact");

            await db.Messages.Where(row => row.Partition == 1).ExecuteUpdateAsync(set => set.SetProperty(row => row.Done, true), token);
            var one = successor.Taken[1];
            var single = new CommitBatch(one.Partition, one.Epoch, one.Position, lease, false, [], [], [])
                { DueBacklog = new Dictionary<int, int> { [one.Partition] = await backlog.CountDueBacklogAsync(one.Partition, 10, token) } };
            Check((await store.CommitAsync(single, token)).Landed && await backlog.ReadPublishedDueBacklogAsync(1, token) == 0,
                "the single-row fence also publishes relief");
            return 0;
        }
        finally { directory.Delete(recursive: true); }
    }

    private static StoredMessage Row(int sequence, int partition, long due = 0, bool done = false) => new()
    {
        Id = "depth-" + sequence, Seq = sequence, Partition = partition, Target = partition + "/depth", Kind = "depth",
        Due = due, Done = done
    };

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }
}
