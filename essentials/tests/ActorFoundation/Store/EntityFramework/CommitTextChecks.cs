using System.Data.Common;
using System.Text.RegularExpressions;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Runtime;
using Kernel.Sim;
using Kernel.Store.Conformance;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Kernel.Ef.Conformance;

/// <summary>
/// The owned commit's statement texts over a fixed workload. An engine that compiles a statement per distinct text (SQL
/// Server) pays for every new text, so the text of a commit must depend only on the batch's shape, never on its values.
/// The workload runs ten-activity workflows one after another on one partition, so every commit after the first of a
/// run has the same shape; then bursts of 1 to 8 workflows started together, so batches carry different row counts of
/// each kind; then it marks 1 to 9 new messages in each of four partitions of an owned set, so each of those commits
/// fences four partitions (lock, multi-row fence, the marks' bound and their epochs per partition). It prints
/// how many owned commit commands ran, how many distinct texts they had and how many of those ran once.
/// <c>--max-distinct N</c> fails the check when there are more than N distinct texts.
/// </summary>
internal static class CommitTextChecks
{
    // Every owned commit command opens with the marker; EF's own commands (the EF commit path, polls, loads) do not.
    private static readonly Regex Owned = new(Regex.Escape(Kernel.EntityFramework.OwnedCommand.Marker.Trim()), RegexOptions.CultureInvariant);

    public static async Task<int> RunAsync(EfProvider provider, string[] options)
    {
        var runs = 40;
        int? maximum = null;
        for (var i = 0; i < options.Length - 1; i++)
        {
            if (options[i] == "--runs") runs = int.Parse(options[i + 1], System.Globalization.CultureInfo.InvariantCulture);
            if (options[i] == "--max-distinct") maximum = int.Parse(options[i + 1], System.Globalization.CultureInfo.InvariantCulture);
        }
        var texts = new Texts();
        await using var provided = await provider.CreateAsync(8, new StoreSetup(), [texts]);
        var store = provided.Store;
        var owner = new Worker("owner", 0, store, new WorkflowInstance(Stress.Models()),
            new WorkerOptions { Lease = TimeSpan.FromHours(1), Partitions = 8 });
        await new DurableHost([owner]).ActivateAsync(owner.Partition);
        await owner.PollAsync();
        texts.Reset();
        var n = 0;
        foreach (var mode in new[] { Sequence.Durable, Sequence.Balanced })
            for (var run = 0; run < runs; run++)
            {
                owner.Post(new Message($"m{++n}", InstanceRef.In(0, $"{mode}{n}"), Kinds.Start, Start: Sequence.Spec(10, mode)), fresh: true);
                await Cost.Drain(owner, poll: false);
            }
        // Bursts of 1 to 8 workflows started together, so the batches carry different numbers of rows of each kind.
        var bursts = 0;
        for (var round = 0; round < runs / 4; round++)
            for (var size = 1; size <= 8; size++, bursts++)
            {
                for (var i = 0; i < size; i++)
                    owner.Post(new Message($"m{++n}", InstanceRef.In(0, $"burst{n}"), Kinds.Start, Start: Sequence.Spec(3, Sequence.Balanced)), fresh: true);
                await Cost.Drain(owner, poll: false);
            }
        // An owned set of four partitions: each commit marks 1 to 9 new messages in each of them.
        var efStore = (Kernel.EntityFramework.EfStore)store;
        var set = await efStore.TakeAsync([1, 2, 3, 4], "text-set", TimeSpan.FromHours(1));
        var marked = 0;
        for (var round = 0; round < runs; round++)
        {
            var keys = new List<InboxKey>();
            foreach (var fence in set.Taken)
                for (var i = 0; i <= round % 9; i++)
                {
                    var message = new Message($"set-{round}-{fence.Partition}-{i}", InstanceRef.In(fence.Partition, $"set{round}"), "ping");
                    await store.AddAsync(message);
                    keys.Add(message.InboxKey);
                }
            var landed = await store.CommitAsync(CommitBatch.Owned(set.Taken, TimeSpan.FromHours(1), false, [], keys, []));
            if (landed.Landed) marked++;
        }
        if (marked != runs)
        {
            Console.WriteLine($"FAIL {runs - marked} of {runs} owned-set commits did not land");
            return 1;
        }
        // A node that holds every partition fences all of them on an empty flush or a heartbeat: 1,024 rows. The fence, the
        // lock and the marks over them must stay within every engine's parameter limit.
        await using (var wide = await provider.CreateAsync(1024, new StoreSetup(), []))
        {
            var all = (Kernel.EntityFramework.EfStore)wide.Store;
            var everything = await all.TakeAsync([.. Enumerable.Range(0, 1024)], "text-wide", TimeSpan.FromHours(1));
            var mark = new Message("wide-mark", InstanceRef.In(1023, "wide"), "ping");
            await wide.Store.AddAsync(mark);
            var empty = await wide.Store.CommitAsync(CommitBatch.Owned(everything.Taken, TimeSpan.FromHours(1), false, [], [], []));
            var marking = await wide.Store.CommitAsync(CommitBatch.Owned(everything.Taken, TimeSpan.FromHours(1), false, [], [mark.InboxKey], []));
            var fenced = await all.FenceAsync([.. everything.Taken.Select(f => new FenceRow(f.Partition, f.Epoch, f.Position, f.Position))]);
            if (everything.Taken.Count != 1024 || !empty.Landed || !marking.Landed || fenced is null)
            {
                Console.WriteLine($"FAIL a fence over all 1,024 partitions: taken {everything.Taken.Count}, empty {empty.Landed}, marking {marking.Landed}, fence {fenced is not null}");
                return 1;
            }
            Console.WriteLine("ok a commit and a fence over all 1,024 partitions land");
        }
        var counted = texts.Read();
        // An actor id longer than SQL Server's (450) and MySQL's (255) key column: the column must refuse it, as it refused a
        // typed parameter. A row set that read it as the column's own type would cut it short and store the shorter id.
        var bounded = provider.Engine is "sqlserver" or "mysql";
        var longId = InstanceRef.In(0, new string('L', 600));
        owner.Post(new Message("long-start", longId, Kinds.Start, Start: Sequence.Spec(1, Sequence.Durable)), fresh: true);
        var drain = Cost.Drain(owner, poll: false);
        if (await Task.WhenAny(drain, Task.Delay(TimeSpan.FromSeconds(60))) != drain)
        {
            Console.WriteLine("FAIL the long actor id's start did not drain within 60 s");
            return 1;
        }
        await drain;
        var stored = await store.LoadAsync([longId.Id, longId.Id[..450], longId.Id[..255]]);
        if (stored.Any(row => row.Id != longId.Id) || stored.Count != (bounded ? 0 : 1))
        {
            Console.WriteLine($"FAIL a {longId.Id.Length}-character actor id: stored {stored.Count} rows of {string.Join(", ", stored.Select(row => row.Id.Length))} characters; expected {(bounded ? "none (the key column refuses it)" : "the whole id")}");
            return 1;
        }
        Console.WriteLine($"ok a {longId.Id.Length}-character actor id is {(bounded ? "refused by the key column" : "stored whole")}, never cut short");
        // Waits apply in the batch's order (FINDINGS 25.2): a turn unsubscribes "Ready" and a later turn subscribes "ready".
        // Where the key compares case-insensitively both name one row, and the wait must be there at the end.
        var waitSet = await efStore.TakeAsync([5], "text-waits", TimeSpan.FromHours(1));
        var waiter = InstanceRef.In(5, "waiter").Id;
        TurnCommit Waits(IReadOnlyList<SubscriptionRow> subscribed, IReadOnlyList<SubscriptionRow> unsubscribed) =>
            new(waiter, null, null, [], [], [], subscribed, unsubscribed, null);
        var first = await store.CommitAsync(CommitBatch.Owned(waitSet.Taken, TimeSpan.FromHours(1), false, [Waits([new("Ready", waiter, "w")], [])], [], []));
        var ordered = await store.CommitAsync(CommitBatch.Owned(waitSet.Taken, TimeSpan.FromHours(1), false,
            [Waits([], [new("Ready", waiter, "w")]), Waits([new("ready", waiter, "w")], [])], [], []));
        var left = (await store.FindSubscriptionsAsync("ready")).Concat(await store.FindSubscriptionsAsync("Ready"))
            .Where(row => row.Instance == waiter).Select(row => row.Key).Distinct().ToList();
        if (!first.Landed || !ordered.Landed || left.Count != 1)
        {
            Console.WriteLine($"FAIL an unsubscribe of Ready then a subscribe of ready: landed {first.Landed}/{ordered.Landed}, waits left [{string.Join(", ", left)}]");
            return 1;
        }
        Console.WriteLine($"ok an unsubscribe of Ready then a subscribe of ready in one batch leaves the wait ({left[0]})");
        // Two subscribes of one wait in two spellings: a case-insensitive key takes them as one row, which must be inserted
        // once (a set insert of both broke SQL Server's key); a case-sensitive key keeps both.
        var twice = await store.CommitAsync(CommitBatch.Owned(waitSet.Taken, TimeSpan.FromHours(1), false,
            [Waits([new("Again", waiter, "w")], []), Waits([new("again", waiter, "w")], [])], [], []));
        var again = (await store.FindSubscriptionsAsync("Again")).Concat(await store.FindSubscriptionsAsync("again"))
            .Where(row => row.Instance == waiter).Select(row => row.Key).Distinct().ToList();
        if (!twice.Landed || again.Count != (bounded ? 1 : 2))
        {
            Console.WriteLine($"FAIL subscribes of Again and again: landed {twice.Landed}, waits [{string.Join(", ", again)}]");
            return 1;
        }
        Console.WriteLine($"ok subscribes of Again and again in one batch land and leave {again.Count} wait{(again.Count == 1 ? "" : "s")}");
        var distinct = counted.Count;
        var once = counted.Count(pair => pair.Value == 1);
        Console.WriteLine($"{provider.Name}: {runs} durable and {runs} balanced ten-activity runs, {bursts} bursts of 1 to 8 three-activity runs, {runs} marks of 1 to 9 messages in each of four partitions: {counted.Values.Sum()} owned commit commands, " +
            $"{distinct} distinct texts, {once} of them used once");
        if (maximum is { } most && distinct > most)
        {
            Console.WriteLine($"FAIL more than {most} distinct owned commit texts");
            return 1;
        }
        return 0;
    }

    private sealed class Texts : DbCommandInterceptor
    {
        private readonly Dictionary<string, int> _seen = new(StringComparer.Ordinal);

        public void Reset() { lock (_seen) _seen.Clear(); }
        public Dictionary<string, int> Read() { lock (_seen) return new(_seen, StringComparer.Ordinal); }

        private void Count(DbCommand command)
        {
            if (!Owned.IsMatch(command.CommandText)) return;
            lock (_seen) _seen[command.CommandText] = _seen.GetValueOrDefault(command.CommandText) + 1;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }
    }
}
