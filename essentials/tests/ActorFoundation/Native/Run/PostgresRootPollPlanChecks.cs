using System.Data.Common;
using System.Text.Json;
using Kernel.Durable;
using Kernel.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using PublicActor = Kernel.WorkflowActor.WorkflowActor;

namespace Kernel.Native.Run;

/// <summary>
/// #6485: the cost of an owner's poll does not depend on how many timers wait beyond its horizon. With 1,000 and then
/// 50,000 future timers in the owned partitions, the shipped profile's poll over its owned set reads no message row,
/// touches a few index pages, and its estimated cost stays flat, below PostgreSQL's JIT threshold. Before the fix the
/// planner could not evaluate the volatile due bound, took a third of the not-done rows as due, and above
/// <c>jit_above_cost</c> compiled the poll on every run (150 to 360 ms each, against under 1 ms of execution).
/// The check uses the plain connection string, so JIT stays at the server default.
/// </summary>
internal static class PostgresRootPollPlanChecks
{
    private const int Partitions = 4;

    private sealed record PollPlan(double Cost, bool Jit, long Buffers, long MessageRows);

    private sealed class PollPlans : DbCommandInterceptor
    {
        internal bool Observe { get; set; }
        internal PollPlan? Last { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!Observe || !command.CommandText.TrimStart().StartsWith("SELECT t.now AS \"Now\"", StringComparison.Ordinal))
                return result;
            Observe = false;
            await using var explain = ((NpgsqlCommand)command).Clone();
            explain.CommandText = "EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) " + command.CommandText;
            using var document = JsonDocument.Parse((string)(await explain.ExecuteScalarAsync(cancellationToken))!);
            var root = document.RootElement[0];
            var plan = root.GetProperty("Plan");
            var messageRows = Nodes(plan)
                .Where(node => node.TryGetProperty("Relation Name", out var relation) && relation.GetString() == "Messages" &&
                    !(node.TryGetProperty("Parent Relationship", out var parent) && parent.GetString() == "SubPlan"))
                .Sum(node => node.GetProperty("Actual Rows").GetInt64() * Math.Max(1, node.GetProperty("Actual Loops").GetInt64()));
            Last = new(plan.GetProperty("Total Cost").GetDouble(), root.TryGetProperty("JIT", out _),
                plan.GetProperty("Shared Hit Blocks").GetInt64() + plan.GetProperty("Shared Read Blocks").GetInt64(), messageRows);
            return result;

            static IEnumerable<JsonElement> Nodes(JsonElement node)
            {
                yield return node;
                if (node.TryGetProperty("Plans", out var nested))
                    foreach (var child in nested.EnumerateArray())
                        foreach (var descendant in Nodes(child))
                            yield return descendant;
            }
        }
    }

    internal static async Task<int> RunAsync()
    {
        var connection = Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
            ?? throw new InvalidOperationException("Use an empty dedicated PostgreSQL database.");
        var plans = new PollPlans();
        var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).AddInterceptors(plans).Options;
        KernelDb Open() => KernelDb.ForPostgresRootShipped(options, new(PublicActor.ActorType, false));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var stop = timeout.Token;
        await using var db = Open();
        Check(await PostgresFixtureDatabase.IsEmptyAsync(db, stop), "the poll plan fixture uses an empty PostgreSQL database");

        var store = new EfStore(Open, postgres: true, fenceInBatch: true) { CommitSql = CommitSql.Owned };
        await store.CreateAsync(Partitions);
        await ShippedComposition.InstallHistoryAsync(store, new PostgresRootAdmission(Open, TimeSpan.FromHours(1)), shipped: true, stop);
        await store.EnableRootSelfSendsAsync(stop);
        await store.EnableRootJobsAsync(stop);
        await store.EnableRootChildrenAsync(stop);
        store.BindWorkerNode();
        var owned = await store.TakeAsync(Enumerable.Range(0, Partitions).ToArray(), "poll-plan", Defaults.Lease, stop);
        Check(owned.Taken.Count == Partitions, "one owner takes every partition, so its poll is the owned-set form");
        var threshold = double.Parse(await db.Database.SqlQueryRaw<string>("SELECT current_setting('jit_above_cost') AS \"Value\"").SingleAsync(stop),
            System.Globalization.CultureInfo.InvariantCulture);

        var few = await PollWith(1_000);
        var many = await PollWith(50_000);
        Check(many.MessageRows == 0 && few.MessageRows == 0,
            $"the poll reads no message row of a timer beyond its horizon ({few.MessageRows} at 1,000 timers, {many.MessageRows} at 50,000)");
        Check(many.Buffers <= Math.Max(200, 2 * few.Buffers),
            $"the poll touches as many pages with 50,000 waiting timers as with 1,000 ({few.Buffers} and {many.Buffers} buffers)");
        Check(many.Cost <= Math.Max(2 * few.Cost, 1_000) && many.Cost < threshold,
            $"the poll's estimated cost does not grow with waiting timers and stays below jit_above_cost {threshold} ({few.Cost} and {many.Cost})");
        Check(!few.Jit && !many.Jit, "PostgreSQL does not JIT-compile the poll");
        return 0;

        async Task<PollPlan> PollWith(int timers)
        {
            await db.Database.ExecuteSqlRawAsync($"""
                INSERT INTO "Messages" ("InboxScope", "Id", "JobGeneration", "Partition", "Target", "Kind", "Payload", "Due", "Seen", "Attempts", "Trial", "Done")
                SELECT -5, 'future-' || n, 0, n % {Partitions}, (n % {Partitions}) || '/future-' || n, '!foundation-self-timer/1', 'T',
                    floor(extract(epoch from clock_timestamp()) * 1000)::bigint + 3600000, 0, 0, 0, false
                FROM generate_series((SELECT count(*) FROM "Messages") + 1, {timers}) AS n
                """, stop);
            await db.Database.ExecuteSqlRawAsync("""ANALYZE "Messages" """, stop);
            plans.Observe = true;
            var polled = await store.PollAsync(owned.Taken, TimeSpan.FromSeconds(10), 500, stop);
            Check(polled.Messages.Count == 0 && plans.Last is not null, $"the poll over {timers} future timers returns nothing due");
            return plans.Last!;
        }
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }
}
