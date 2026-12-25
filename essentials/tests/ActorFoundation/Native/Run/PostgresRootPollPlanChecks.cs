using System.Data.Common;
using System.Text.Json;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Postgres;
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
/// Then, behind 10,000 and 100,000 timers that have come due, the poll still visits about one page: it reads each
/// partition's due timers in due order and stops when the page is full, and each target's rows in the page are a Seq
/// prefix of its due rows. The check uses the plain connection string, so JIT stays at the server default.
/// </summary>
internal static class PostgresRootPollPlanChecks
{
    private const int Partitions = 4;

    // MessageRows counts the message rows a scan returned, Visited adds those its filter removed.
    private sealed record PollPlan(double Cost, bool Jit, long Buffers, long MessageRows, long Returned, long Visited);

    private sealed class PollPlans : DbCommandInterceptor
    {
        internal bool Observe { get; set; }
        internal PollPlan? Last { get; private set; }
        internal PollPlan? Journal { get; private set; }
        internal (string Text, NpgsqlParameter[] Parameters)? Poll { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("p.\"Position\" AS \"HeadPosition\"", StringComparison.Ordinal))
                Journal = await ExplainAsync((NpgsqlCommand)command, cancellationToken);
            if (!Observe || !command.CommandText.Contains("SELECT t.now AS \"Now\"", StringComparison.Ordinal))
                return result;
            Observe = false;
            Poll = (command.CommandText, [.. ((NpgsqlCommand)command).Parameters.Select(parameter => parameter.Clone())]);
            Last = await ExplainAsync((NpgsqlCommand)command, cancellationToken);
            return result;
        }

        // EXPLAIN ANALYZE of the poll's statement on the command's connection.
        internal static async Task<PollPlan> ExplainAsync(NpgsqlCommand command, CancellationToken cancellationToken)
        {
            await using var explain = command.Clone();
            explain.CommandText = "EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) " + command.CommandText;
            using var document = JsonDocument.Parse((string)(await explain.ExecuteScalarAsync(cancellationToken))!);
            var root = document.RootElement[0];
            var plan = root.GetProperty("Plan");
            var scans = Nodes(plan)
                .Where(node => node.TryGetProperty("Relation Name", out var relation) && relation.GetString() == "elsa_engine_message" &&
                    !(node.TryGetProperty("Parent Relationship", out var parent) && parent.GetString() == "SubPlan")).ToArray();
            var messageRows = scans.Sum(node => node.GetProperty("Actual Rows").GetInt64() * Math.Max(1, node.GetProperty("Actual Loops").GetInt64()));
            var removed = scans.Sum(node => (Removed(node, "Rows Removed by Filter") + Removed(node, "Rows Removed by Index Recheck")) *
                Math.Max(1, node.GetProperty("Actual Loops").GetInt64()));
            return new(plan.GetProperty("Total Cost").GetDouble(), root.TryGetProperty("JIT", out _),
                plan.GetProperty("Shared Hit Blocks").GetInt64() + plan.GetProperty("Shared Read Blocks").GetInt64(), messageRows,
                plan.GetProperty("Actual Rows").GetInt64(), messageRows + removed);

            static long Removed(JsonElement node, string property) => node.TryGetProperty(property, out var rows) ? rows.GetInt64() : 0;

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
        KernelDb Open() => PostgresPreviewHosting.CreateShippedContext(options, PublicActor.ActorType, protectsStarts: false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var stop = timeout.Token;
        await using var db = Open();
        Check(await PostgresFixtureDatabase.IsEmptyAsync(db, stop), "the poll plan fixture uses an empty PostgreSQL database");

        var store = new EfStore(Open, postgres: true, fenceInBatch: true) { CommitSql = CommitSql.Owned };
        await ProductStore.PrepareAsync(Open, stop, Partitions);
        await store.PrepareOwnerAsync(stop);
        store.BindWorkerNode();
        var owned = await store.TakeAsync(Enumerable.Range(0, Partitions).ToArray(), "poll-plan", Defaults.Lease, stop);
        Check(owned.Taken.Count == Partitions, "one owner takes every partition, so its poll is the owned-set form");
        // A store with no roots bound polls the owned set in the plain row form, with the same array parameters.
        var unbound = new EfStore(Open, postgres: true, fenceInBatch: true) { CommitSql = CommitSql.Owned };
        Check((await unbound.PollAsync(owned.Taken, TimeSpan.FromSeconds(10), 500, stop)).Messages.Count == 0,
            "a store with no roots bound polls the owned set");
        var threshold = double.Parse(await db.Database.SqlQueryRaw<string>("SELECT current_setting('jit_above_cost') AS \"Value\"").SingleAsync(stop),
            System.Globalization.CultureInfo.InvariantCulture);

        // Each state is explained twice: with the parameters bound per execution, and in the generic plan that a prepared
        // statement switches to. Npgsql prepares the poll, whose text is the same for every owner, so the generic plan is
        // the one most polls run.
        var (few, fewGeneric) = await PollWith(1_000);
        var (many, manyGeneric) = await PollWith(50_000);
        foreach (var (mode, small, large) in new[] { ("custom", few, many), ("generic", fewGeneric, manyGeneric) })
        {
            Check(large.MessageRows == 0 && small.MessageRows == 0,
                $"the {mode} poll reads no message row of a timer beyond its horizon ({small.MessageRows} at 1,000 timers, {large.MessageRows} at 50,000)");
            Check(large.Buffers <= Math.Max(200, 2 * small.Buffers),
                $"the {mode} poll touches as many pages with 50,000 waiting timers as with 1,000 ({small.Buffers} and {large.Buffers} buffers)");
            // The page's prefix check prices one probe per row the planner expects, which tracks its estimate of due rows.
            Check(large.Cost <= Math.Max(3 * small.Cost, 1_000) && large.Cost < threshold,
                $"the {mode} poll's estimated cost does not grow with waiting timers and stays below jit_above_cost {threshold} ({small.Cost} and {large.Cost})");
            Check(!small.Jit && !large.Jit, $"PostgreSQL does not JIT-compile the {mode} poll");
        }

        // A backlog of due timers behind the page: the poll reads them in due order and stops, so the rows it visits do
        // not grow with the backlog (#6485: 215,417 due timers, each poll 1 to 8 s, the resume starved).
        const int limit = 500;
        // A target's page rows are a Seq prefix of its due rows, which its turn's settled read requires. One target has an
        // undelayed row behind an earlier timer that came due late; another has more due timers than a page, all due
        // before its own earliest one. The page carries the first target's timer with its later row, and starts the
        // second target at its earliest row, so its partition's due-order window cannot hold it back.
        var arrived = await db.Database.SqlQueryRaw<long>("""SELECT floor(extract(epoch from clock_timestamp()) * 1000)::bigint AS "Value" """).SingleAsync(stop);
        await db.Database.ExecuteSqlRawAsync($"""
            INSERT INTO "elsa_engine_message" ("InboxScope", "Id", "JobGeneration", "Partition", "Target", "Kind", "Payload", "Due", "Seen", "Attempts", "Trial", "Done")
            VALUES (-1, 'order-timer', 0, 1, '1/order', 'kernel.publish', 'P', {arrived} - 1000, 0, 0, 0, false),
                   (-1, 'order-later', 0, 1, '1/order', 'kernel.publish', 'P', 0, 0, 0, 0, false),
                   (-1, 'stall-head', 0, 2, '2/stall', 'kernel.publish', 'P', {arrived} - 1000, 0, 0, 0, false);
            INSERT INTO "elsa_engine_message" ("InboxScope", "Id", "JobGeneration", "Partition", "Target", "Kind", "Payload", "Due", "Seen", "Attempts", "Trial", "Done")
            SELECT -1, 'stall-' || n, 0, 2, '2/stall', 'kernel.publish', 'P', {arrived} - 700000 + n, 0, 0, 0, false
            FROM generate_series(1, {limit + 5}) AS n;
            """, stop);
        var ordered = await PageIds();
        Check(ordered.Contains("order-timer") && ordered.Contains("order-later"),
            "a target's undelayed row comes with its earlier timer that came due later");
        Check(ordered.Contains("stall-head") && !ordered.Contains($"stall-{limit + 5}"),
            $"a target whose due-order window is all later rows starts at its earliest due row ({ordered.Count} rows)");
        await db.Database.ExecuteSqlRawAsync("""UPDATE "elsa_engine_message" SET "Done" = true WHERE "Id" LIKE 'order-%' OR "Id" LIKE 'stall-%'""", stop);
        var (tenThousand, tenThousandGeneric) = await PollDue(10_000);
        var (hundredThousand, hundredThousandGeneric) = await PollDue(100_000);
        foreach (var (mode, small, large) in new[] { ("custom", tenThousand, hundredThousand), ("generic", tenThousandGeneric, hundredThousandGeneric) })
        {
            Check(small.Returned == limit && large.Returned == limit,
                $"a {mode} poll over a backlog of due timers returns a full page ({small.Returned} and {large.Returned})");
            // A page of rows to pick the targets, and each target's due rows from its earliest: one row each here.
            Check(large.MessageRows <= 3 * limit,
                $"the {mode} poll visits about one page of due timers however long the backlog ({small.MessageRows} at 10,000 due, {large.MessageRows} at 100,000)");
            // About eight buffers per row of the page: the due-order index entry and the birth that qualifies it, then the
            // target's index descent, its row and the birth again, each birth an exact index lookup. With a smaller backlog the
            // planner may read the partition with a bitmap instead, which it chooses only while that is cheaper.
            Check(large.Buffers <= 9 * limit,
                $"the {mode} poll touches a page's worth of buffers however long the backlog ({small.Buffers} at 10,000 due, {large.Buffers} at 100,000)");
        }
        // Over due rows the planner prices each row's correlated filters high whether or not they run, so its estimate is
        // not a measure here, and is what the connection default jit=off is for (EfPostgresConnectionDefaults).

        // A turn's settled read finds one actor's due inputs on IX_elsa_engine_message_Partition_Target_Seq, however many rows its
        // partition holds (#6485: 5.3 ms per resume at 1,000,000 parked rows, when it read every row of the partition).
        var near = await SettleWith(1_000);
        var far = await SettleWith(100_000);
        foreach (var (mode, rows, plan) in new[] { ("custom", 1_000, near.Custom), ("generic", 1_000, near.Generic),
                     ("custom", 100_000, far.Custom), ("generic", 100_000, far.Generic) })
        {
            Check(plan.Returned == 1 && plan.Visited == 1,
                $"the {mode} settled read at {rows:N0} parked rows reads only its actor's input ({plan.Visited} message rows)");
            Check(plan.Buffers <= 20, $"the {mode} settled read at {rows:N0} parked rows touches a few pages ({plan.Buffers} buffers)");
        }

        // A watcher of a run asks for its journal from the partition's head, where no commit of the run stands, so it must find
        // its place from the run's last commit and not walk the run.
        const int commits = 20_000;
        var watched = new string('a', 64);
        await db.Database.ExecuteSqlRawAsync($"""
            INSERT INTO "elsa_engine_actor" ("Id", "Partition", "Model", "Definition", "Status", "State", "Revision", "History", "Suspended", "StateVersion", "Tenant", "Reference")
            VALUES ('1/watched', 1, '', '', 0, '', {commits}, 0, false, 1, 'watcher', '{watched}');
            INSERT INTO "elsa_engine_root" ("Reference", "Tenant", "Actor", "Partition", "Creation", "Creator", "Fingerprint")
            VALUES ('{watched}', 'watcher', '1/watched', 1, 1, '', '');
            INSERT INTO "elsa_engine_journal" ("Partition", "Position", "Actor", "Revision", "Entries", "EntryBytes", "FirstSequence", "LastSequence")
            SELECT 1, n * 2, '1/watched', n, '[]', 2, n, n FROM generate_series(1, {commits}) AS n;
            """, stop);
        await db.Database.ExecuteSqlRawAsync("""ANALYZE "elsa_engine_journal" """, stop);
        foreach (var (from, expected) in new[] { (2 * commits + 1, 0), (2 * commits - 1, 1), (commits, 10), (0, 10) })
        {
            var page = await store.ReadRootJournalAsync("watcher", watched, from, 10, stop);
            Check(page.Rows.Count == expected && plans.Journal!.Buffers <= 40,
                $"the journal of a run of {commits:N0} commits from position {from} reads a few pages ({plans.Journal!.Buffers} buffers)");
        }
        return 0;

        // Parked timers of other actors over the partitions, and the one due timer of the actor taking its turn. The read's
        // predicate is SettleRootInputsAsync's (EfStore.RootTurn.cs), explained with its parameters bound per execution
        // and in the generic plan a prepared statement switches to.
        async Task<(PollPlan Custom, PollPlan Generic)> SettleWith(int parked)
        {
            await db.Database.ExecuteSqlRawAsync($"""
                INSERT INTO "elsa_engine_message" ("InboxScope", "Id", "JobGeneration", "Partition", "Target", "Kind", "Payload", "Due", "Seen", "Attempts", "Trial", "Done")
                SELECT {EfStore.RootSelfScope}, 'parked-' || n, 0, n % {Partitions}, (n % {Partitions}) || '/parked-' || n, '!foundation-self-timer/1', 'T',
                    floor(extract(epoch from clock_timestamp()) * 1000)::bigint - 600000 + n, 0, 0, 0, false
                FROM generate_series((SELECT count(*) FROM "elsa_engine_message" WHERE "Id" LIKE 'parked-%') + 1, {parked}) AS n
                """, stop);
            await db.Database.ExecuteSqlRawAsync("""ANALYZE "elsa_engine_message" """, stop);
            var target = FormattableString.Invariant($"{parked % Partitions}/parked-{parked}");
            await using var session = new NpgsqlConnection(connection);
            await session.OpenAsync(stop);
            await using (var prepare = new NpgsqlCommand("""
                PREPARE settle(text, integer, integer, integer, boolean) AS SELECT * FROM "elsa_engine_message" m
                WHERE "Target" = $1 AND "Partition" = $2 AND ("InboxScope" = $3 OR $5 AND "InboxScope" = $4) AND "EventMatch" IS NULL
                    AND NOT "Done" AND "Due" <= floor(extract(epoch from clock_timestamp()) * 1000)::bigint
                ORDER BY "Seq" LIMIT 1 FOR UPDATE OF m
                """, session))
                await prepare.ExecuteNonQueryAsync(stop);
            async Task<PollPlan> Explain(string mode)
            {
                await using (var set = new NpgsqlCommand($"SET plan_cache_mode = {mode}", session)) await set.ExecuteNonQueryAsync(stop);
                await using var execute = new NpgsqlCommand(FormattableString.Invariant(
                    $"EXECUTE settle('{target}', {parked % Partitions}, {InboxKey.FoundationOccurrenceScope}, {EfStore.RootSelfScope}, true)"), session);
                return await PollPlans.ExplainAsync(execute, stop);
            }
            return (await Explain("force_custom_plan"), await Explain("force_generic_plan"));
        }

        // The Ids of the page the owner's captured poll statement returns now.
        async Task<HashSet<string>> PageIds()
        {
            await using var session = new NpgsqlConnection(connection);
            await session.OpenAsync(stop);
            var (text, parameters) = plans.Poll!.Value;
            await using var poll = new NpgsqlCommand(text, session);
            foreach (var parameter in parameters) poll.Parameters.Add(parameter.Clone());
            await using var reader = await poll.ExecuteReaderAsync(stop);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var column = reader.GetOrdinal("Id");
            while (await reader.ReadAsync(stop))
                if (!reader.IsDBNull(column)) ids.Add(reader.GetString(column));
            return ids;
        }

        // Due rows the poll offers without an actor behind them: public event tickets (scope -1) with a past due time, as a
        // timer that has come due has. They are not valid tickets, so the check explains the owner's captured poll
        // statement over them instead of decoding its page.
        async Task<(PollPlan Custom, PollPlan Generic)> PollDue(int due)
        {
            await db.Database.ExecuteSqlRawAsync($"""
                INSERT INTO "elsa_engine_message" ("InboxScope", "Id", "JobGeneration", "Partition", "Target", "Kind", "Payload", "Due", "Seen", "Attempts", "Trial", "Done")
                SELECT -1, 'due-' || n, 0, n % {Partitions}, (n % {Partitions}) || '/due-' || n, 'kernel.publish', 'P',
                    floor(extract(epoch from clock_timestamp()) * 1000)::bigint - 600000 + n, 0, 0, 0, false
                FROM generate_series((SELECT count(*) FROM "elsa_engine_message" WHERE "Id" LIKE 'due-%') + 1, {due}) AS n
                """, stop);
            await db.Database.ExecuteSqlRawAsync("""ANALYZE "elsa_engine_message" """, stop);
            await using var session = new NpgsqlConnection(connection);
            await session.OpenAsync(stop);
            var (text, parameters) = plans.Poll!.Value;
            await using var poll = new NpgsqlCommand(text, session);
            foreach (var parameter in parameters) poll.Parameters.Add(parameter.Clone());
            return (await PollPlans.ExplainAsync(poll, stop), await GenericPollPlan());
        }

        // The captured poll as a prepared statement, explained in its generic plan: the plan the poll keeps once Npgsql has
        // prepared it on a connection, which knows the owned partitions only as parameters.
        async Task<PollPlan> GenericPollPlan()
        {
            await using var session = new NpgsqlConnection(connection);
            await session.OpenAsync(stop);
            var (text, parameters) = plans.Poll!.Value;
            Check(parameters.Length > 0 && parameters.All(parameter => parameter.Value is int[] or long[] or string[]),
                $"the poll's owned set and its withheld cohorts are array parameters ({parameters.Length} parameters)");
            for (var i = parameters.Length - 1; i >= 0; i--)
                text = text.Replace("@" + parameters[i].ParameterName.TrimStart('@'), FormattableString.Invariant($"${i + 1}"), StringComparison.Ordinal);
            var types = string.Join(", ", parameters.Select(parameter => parameter.Value switch { int[] => "integer[]", long[] => "bigint[]", _ => "text[]" }));
            var values = string.Join(", ", parameters.Select(parameter => parameter.Value switch
            {
                int[] ints => $"'{{{string.Join(",", ints)}}}'::integer[]",
                long[] longs => $"'{{{string.Join(",", longs)}}}'::bigint[]",
                string[] texts => $"'{{{string.Join(",", texts.Select(t => "\"" + t.Replace("'", "''", StringComparison.Ordinal) + "\""))}}}'::text[]",
                _ => throw new InvalidOperationException("an unexpected poll parameter"),
            }));
            await using (var prepare = new NpgsqlCommand($"SET plan_cache_mode = force_generic_plan; PREPARE poll({types}) AS {text}", session))
                await prepare.ExecuteNonQueryAsync(stop);
            await using var execute = new NpgsqlCommand($"EXECUTE poll({values})", session);
            var plan = await PollPlans.ExplainAsync(execute, stop);
            await using var count = new NpgsqlCommand("SELECT generic_plans FROM pg_prepared_statements WHERE name = 'poll'", session);
            Check((long)(await count.ExecuteScalarAsync(stop))! == 1, "the prepared poll is explained in its generic plan");
            return plan;
        }

        async Task<(PollPlan Custom, PollPlan Generic)> PollWith(int timers)
        {
            await db.Database.ExecuteSqlRawAsync($"""
                INSERT INTO "elsa_engine_message" ("InboxScope", "Id", "JobGeneration", "Partition", "Target", "Kind", "Payload", "Due", "Seen", "Attempts", "Trial", "Done")
                SELECT -5, 'future-' || n, 0, n % {Partitions}, (n % {Partitions}) || '/future-' || n, '!foundation-self-timer/1', 'T',
                    floor(extract(epoch from clock_timestamp()) * 1000)::bigint + 3600000, 0, 0, 0, false
                FROM generate_series((SELECT count(*) FROM "elsa_engine_message") + 1, {timers}) AS n
                """, stop);
            await db.Database.ExecuteSqlRawAsync("""ANALYZE "elsa_engine_message" """, stop);
            plans.Observe = true;
            var polled = await store.PollAsync(owned.Taken, TimeSpan.FromSeconds(10), 500, stop);
            Check(polled.Messages.Count == 0 && plans.Last is not null, $"the poll over {timers} future timers returns nothing due");
            return (plans.Last!, await GenericPollPlan());
        }
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }
}
