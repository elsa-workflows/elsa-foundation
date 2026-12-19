using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using CShells;
using Elsa.ActorFoundation.Hosting;
using Elsa.Api.AspNetCore;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Publishing.Api.Authorization;
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Services;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.KernelApi;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Kernel.Foundation.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed partial class KernelPublishedExecuteTests
{
    /// <summary>
    /// A measurement, not a check: PostgreSQL's cost per workflow on the shipped profile, for the efficiency goal of
    /// 2 December (#6350). Runs only when KERNEL_DATABASE_COST names a report file (and the shared database is set):
    /// warm-up, then runs one at a time of a simple workflow (three lines, one commit) and of a waiting one (a 50 ms
    /// delay between two lines, two commits). Per run it reports the statements and their execution and planning time
    /// (pg_stat_statements), each trigger function's own time (track_functions = all), rows and bytes written per
    /// table, WAL bytes, and, with KERNEL_DATABASE_COST_CONTAINER, the database container's CPU (cgroup v2).
    /// </summary>
    [SkippableFact]
    public async Task PostgreSql_workflow_database_cost_report()
    {
        var file = Environment.GetEnvironmentVariable("KERNEL_DATABASE_COST");
        Skip.If(string.IsNullOrWhiteSpace(file), "Set KERNEL_DATABASE_COST to a report file to measure.");
        var maintenance = Environment.GetEnvironmentVariable(SharedDatabase);
        Skip.If(string.IsNullOrWhiteSpace(maintenance), SharedDatabaseRequired);
        var runs = int.TryParse(Environment.GetEnvironmentVariable("KERNEL_DATABASE_COST_RUNS"), out var count) ? count : 200;
        Assert.True(runs > 0, "KERNEL_DATABASE_COST_RUNS must be a positive number of measured runs.");
        var container = Environment.GetEnvironmentVariable("KERNEL_DATABASE_COST_CONTAINER");
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        var token = deadline.Token;
        await using var statistics = new Npgsql.NpgsqlConnection(maintenance);
        await statistics.OpenAsync(token);
        Skip.IfNot(await ScalarAsync<bool>(statistics, """
            SELECT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'pg_stat_statements')
            """, token), "Requires pg_stat_statements in the shared database.");

        await using var database = await SharedPostgresDatabase.CreateAsync("database_cost", token);
        // The measured database's own setting decides whether its functions are tracked.
        await using (var check = new Npgsql.NpgsqlConnection(database.ConnectionString))
        {
            await check.OpenAsync(token);
            Skip.IfNot(await ScalarAsync<bool>(check, """
                SELECT current_setting('track_functions') = 'all'
                    AND coalesce(current_setting('pg_stat_statements.track_planning', true), 'off') = 'on'
                """, token), "Requires track_functions = all and pg_stat_statements.track_planning = on on the measured database (set them server-wide).");
        }
        var shared = new Npgsql.NpgsqlConnectionStringBuilder(database.ConnectionString) { MaxAutoPrepare = 256, AutoPrepareMinUsages = 3 };
        // As the shipped shells configure it (CacheWorkflowExecutables: true), so the report measures what they pay.
        // KERNEL_DATABASE_COST_FIRST_TURN=false measures durable admission and the owner's later turn; KERNEL_DATABASE_COST_OWNERS
        // sets the local owners (default: the host's own default). KERNEL_DATABASE_COST_CONCURRENCY lists the concurrent callers
        // per pass, for example "1,8,32" (default 1). KERNEL_DATABASE_COST_GROUP_COMMIT=false turns the owners' group commit off;
        // KERNEL_DATABASE_COST_GROUP_COMMIT_IN_FLIGHT sets how many group commits may be in flight. The "mixed" cell starts
        // three publications in turn (two simple, one waiting), so groups of one publication meet the others.
        var firstTurn = !string.Equals(Environment.GetEnvironmentVariable("KERNEL_DATABASE_COST_FIRST_TURN"), "false", StringComparison.OrdinalIgnoreCase);
        int? owners = int.TryParse(Environment.GetEnvironmentVariable("KERNEL_DATABASE_COST_OWNERS"), out var ownerCount) ? ownerCount : null;
        var concurrencies = (Environment.GetEnvironmentVariable("KERNEL_DATABASE_COST_CONCURRENCY") ?? "1")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(int.Parse).ToArray();
        Assert.All(concurrencies, callers => Assert.InRange(callers, 1, 256));
        await using var app = await BuildAtomicHostAsync(shared.ConnectionString, shared.ConnectionString, null, token, firstTurn: firstTurn,
            owners: owners, cacheExecutables: true,
            groupCommit: Environment.GetEnvironmentVariable("KERNEL_DATABASE_COST_GROUP_COMMIT") is { } grouped ? bool.Parse(grouped) : null,
            groupCommitInFlight: int.TryParse(Environment.GetEnvironmentVariable("KERNEL_DATABASE_COST_GROUP_COMMIT_IN_FLIGHT"), out var inFlight) ? inFlight : null);
        var simple = ExecutableOf("cost-simple", "cost-simple", Sequence("sequence",
            WriteLine("one", Literal("text", "one")), WriteLine("two", Literal("text", "two")), WriteLine("three", Literal("text", "three"))));
        var simpleB = ExecutableOf("cost-simple-b", "cost-simple-b", Sequence("sequence",
            WriteLine("one", Literal("text", "one")), WriteLine("two", Literal("text", "two")), WriteLine("three", Literal("text", "three"))));
        var waiting = ExecutableOf("cost-waiting", "cost-waiting", Sequence("sequence",
            WriteLine("before", Literal("text", "before")), Node("delay", Types.Delay, [Literal("Duration", "00:00:00.050", "TimeSpan")]),
            WriteLine("after", Literal("text", "after"))));
        await Kernel.Foundation.Postgres.PostgresPreviewHosting.InstallFailedDeliveryRecoveryAsync(
            new DbContextOptionsBuilder<Kernel.EntityFramework.KernelDb>().UseNpgsql(shared.ConnectionString).Options,
            Kernel.WorkflowActor.WorkflowActor.ActorType, protectsStarts: true, publisherScope: null, sharedDatabase: false, token);
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        await stores.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
        foreach (var executable in new[] { simple, waiting, simpleB })
        {
            await stores.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(executable, token);
            var id = executable.Identity;
            var now = DateTimeOffset.UtcNow;
            var source = new WorkflowExecutableSourceReference("candidate", id.ArtifactId, "definition", id.DefinitionId, id.ArtifactVersion,
                id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published);
            var activated = await stores.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(
                new(executable, source, "default", "publish-" + id.DefinitionId, WorkflowActivationSource.Publishing, 0), token);
            Assert.True(activated.Succeeded, activated.Diagnostic);
        }

        var shell = app.Services.GetRequiredService<KernelShellRuntime>();
        await shell.StartAsync(token);
        HttpClient? http = null;
        Contract.IActorReads? reads = null;
        var report = new StringBuilder(
            $"Database cost per workflow, shipped PostgreSQL profile, {runs} measured runs each; first turn {(firstTurn ? "atomic" : "durable")}, owners {owners?.ToString(CultureInfo.InvariantCulture) ?? "host default"}\n");
        try
        {
            await app.StartAsync(token);
            var address = Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
            http = new HttpClient { BaseAddress = new(address) };
            reads = await shell.ReadAsync(token);
            await using var target = new Npgsql.NpgsqlConnection(database.ConnectionString);
            await target.OpenAsync(token);
            // The local owners take their partitions over the first seconds; one without a partition takes no start.
            var owning = Stopwatch.StartNew();
            while (firstTurn && shell.OwnersHoldingPartitions < (owners ?? 4) && owning.Elapsed < TimeSpan.FromSeconds(60))
                await Task.Delay(50, token);
            report.AppendLine(CultureInfo.InvariantCulture, $"{shell.OwnersHoldingPartitions} local owners held a partition after {owning.ElapsedMilliseconds} ms");
            foreach (var (name, executable) in new[] { ("simple", new[] { simple }), ("waiting", [waiting]), ("mixed", [simple, waiting, simpleB]) })
            foreach (var callers in concurrencies)
            {
                await RunManyAsync(executable, Math.Max(40, callers * 4), callers, null);
                // The warm-up's counters must reach the shared statistics before the reset, or they are added later.
                var warmFlushed = await FlushedAsync(target);
                await ScalarAsync<object?>(statistics, $"SELECT pg_stat_statements_reset(0, (SELECT oid FROM pg_database WHERE datname = '{shared.Database}'), 0)", token);
                await ScalarAsync<object?>(target, "SELECT pg_stat_reset()", token);
                var tablesBefore = await TablesAsync(target);
                var wal = await ScalarAsync<string>(target, "SELECT pg_current_wal_lsn()::text", token);
                var transactionsBefore = await ScalarAsync<long>(target, "SELECT xact_commit FROM pg_stat_database WHERE datname = current_database()", token);
                var cpu = container is null ? 0 : await ContainerCpuAsync(container);
                var groupsBefore = shell.GroupCommitCounts;
                var sizesBefore = shell.GroupCommitSizes;
                var latencies = new System.Collections.Concurrent.ConcurrentBag<double>();
                var clock = Stopwatch.StartNew();
                await RunManyAsync(executable, runs, callers, latencies);
                clock.Stop();
                var cpuUsed = container is null ? 0 : await ContainerCpuAsync(container) - cpu;
                var walBytes = await ScalarAsync<decimal>(target, $"SELECT pg_wal_lsn_diff(pg_current_wal_lsn(), '{wal}')", token);
                double PerRun(double value) => value / runs;
                var databaseCpu = container is null ? "" : string.Create(CultureInfo.InvariantCulture, $"; database CPU {PerRun(cpuUsed) / 1000:F3} ms");
                var sorted = latencies.Order().ToArray();
                double Percentile(double p) => sorted[Math.Min(sorted.Length - 1, (int)Math.Floor(p * sorted.Length))];
                report.AppendLine(CultureInfo.InvariantCulture,
                    $"\n== {name}, {callers} concurrent: {runs / clock.Elapsed.TotalSeconds:F1} workflows/s; latency p50 {Percentile(0.5):F1} ms, p95 {Percentile(0.95):F1} ms; WAL {PerRun((double)walBytes) / 1024:F1} KiB{databaseCpu} per workflow");
                var totals = await RowsAsync(statistics, $"""
                    SELECT coalesce(sum(calls), 0)::float8, coalesce(sum(total_exec_time), 0)::float8, coalesce(sum(total_plan_time), 0)::float8
                    FROM pg_stat_statements WHERE dbid = (SELECT oid FROM pg_database WHERE datname = '{shared.Database}')
                    """);
                report.AppendLine(CultureInfo.InvariantCulture,
                    $"statements {PerRun(totals[0][0]):F1}, execution {PerRun(totals[0][1]):F3} ms, planning {PerRun(totals[0][2]):F3} ms per workflow");
                // Explicit transactions as COMMIT statements; reads outside a transaction are not among them.
                var commits = await RowsAsync(statistics, $"""
                    SELECT coalesce(sum(calls), 0)::float8 FROM pg_stat_statements
                    WHERE dbid = (SELECT oid FROM pg_database WHERE datname = '{shared.Database}') AND upper(btrim(query)) IN ('COMMIT', 'END')
                    """);
                report.AppendLine(CultureInfo.InvariantCulture, $"explicit transactions (COMMIT) {PerRun(commits[0][0]):F2} per workflow");
                var groups = shell.GroupCommitCounts;
                report.AppendLine(CultureInfo.InvariantCulture,
                    $"group commits {groups.Groups - groupsBefore.Groups} taking {groups.GroupedSteps - groupsBefore.GroupedSteps} steps; {groups.AloneSteps - groupsBefore.AloneSteps} steps alone; owners holding partitions {shell.OwnersHoldingPartitions}");
                var sizes = shell.GroupCommitSizes;
                string[] startBuckets = ["1", "2", "3-4", "5-8", "9-16", "17-32", "33-64", "65+"];
                report.AppendLine(CultureInfo.InvariantCulture, $"first-turn commits by starts: {string.Join(" ", startBuckets.Select((bucket, i) => $"{bucket}={sizes.StartsPerCommit[i] - sizesBefore.StartsPerCommit[i]}"))}");
                report.AppendLine(CultureInfo.InvariantCulture, $"merged writes by steps: {string.Join(" ", Enumerable.Range(1, 8).Select(i => $"{(i == 8 ? "9+" : (i + 1).ToString(CultureInfo.InvariantCulture))}={sizes.StepsPerGroup[i] - sizesBefore.StepsPerGroup[i]}"))}");
                // KERNEL_DATABASE_COST_TOP lists more statements (default 15), for attributing a path's statements.
                var top = int.TryParse(Environment.GetEnvironmentVariable("KERNEL_DATABASE_COST_TOP"), out var listed) && listed > 0 ? listed : 15;
                report.AppendLine("top statements by time (calls per workflow, execution and planning ms per workflow):");
                foreach (var statement in await NamedRowsAsync(statistics, $"""
                    SELECT left(regexp_replace(query, '\s+', ' ', 'g'), 200), calls::float8, total_exec_time::float8, total_plan_time::float8
                    FROM pg_stat_statements WHERE dbid = (SELECT oid FROM pg_database WHERE datname = '{shared.Database}')
                    ORDER BY total_exec_time + total_plan_time DESC LIMIT {top}
                    """))
                    report.AppendLine(CultureInfo.InvariantCulture,
                        $"  {PerRun(statement.Values[0]):F2} x, {PerRun(statement.Values[1]):F3} + {PerRun(statement.Values[2]):F3} ms: {statement.Name}");
                // The statement statistics above are read at once, before the host's idle work adds to them. The function
                // and table counters are read once every backend has reported the measured runs' work.
                var measuredFlushed = await FlushedAsync(target);
                if (!warmFlushed || !measuredFlushed)
                    report.AppendLine("function and table counters: a backend did not report within 60 s; they may be incomplete");
                var transactionsAfter = await ScalarAsync<long>(target, "SELECT xact_commit FROM pg_stat_database WHERE datname = current_database()", token);
                report.AppendLine(CultureInfo.InvariantCulture,
                    $"all committed transactions (pg_stat_database, includes the harness's reads and idle work) {PerRun(transactionsAfter - transactionsBefore):F2} per workflow");
                report.AppendLine("trigger and SQL functions, own time per workflow (ms) and calls per workflow:");
                foreach (var function in await NamedRowsAsync(target, """
                    SELECT funcname, self_time::float8, calls::float8 FROM pg_stat_user_functions WHERE calls > 0 ORDER BY self_time DESC
                    """))
                    report.AppendLine(CultureInfo.InvariantCulture, $"  {function.Name}: {PerRun(function.Values[0]):F3} ms, {PerRun(function.Values[1]):F2} calls");
                report.AppendLine("rows inserted and bytes grown per workflow, by table:");
                var tablesAfter = await TablesAsync(target);
                foreach (var (table, (rows, bytes)) in tablesAfter.OrderByDescending(t => t.Value.Bytes))
                {
                    var (rowsBefore, bytesBefore) = tablesBefore.GetValueOrDefault(table);
                    if (rows - rowsBefore <= 0 && bytes - bytesBefore <= 0) continue;
                    report.AppendLine(CultureInfo.InvariantCulture, $"  {table}: {PerRun(rows - rowsBefore):F2} rows, {PerRun(bytes - bytesBefore):F0} bytes");
                }
                // The executable pin a start writes, by part: heap and indexes per row, and the average stored column sizes.
                var pins = await RowsAsync(target, """
                    SELECT count(*)::float8, pg_relation_size('"RuntimeKernelExecutablePins"')::float8,
                        pg_indexes_size('"RuntimeKernelExecutablePins"')::float8, coalesce(avg(pg_column_size(p.*)), 0)::float8,
                        coalesce(avg(octet_length(p."ContentJson")), 0)::float8, coalesce(avg(octet_length(p."ScopeKey")), 0)::float8,
                        coalesce(avg(octet_length(p."ArtifactId")), 0)::float8
                    FROM "RuntimeKernelExecutablePins" p
                    """);
                if (pins[0][0] > 0)
                    report.AppendLine(CultureInfo.InvariantCulture,
                        $"executable pins: {pins[0][0]:F0} rows; heap {pins[0][1] / pins[0][0]:F0} and indexes {pins[0][2] / pins[0][0]:F0} bytes per row; average row {pins[0][3]:F0} bytes, ContentJson {pins[0][4]:F0}, ScopeKey {pins[0][5]:F0}, ArtifactId {pins[0][6]:F0}");
                if (pins[0][0] > 0)
                    foreach (var sample in await NamedRowsAsync(target, """
                        SELECT "ContentJson", 0::float8 FROM "RuntimeKernelExecutablePins" ORDER BY "InsertionOrdinal" DESC LIMIT 1
                        """))
                        report.AppendLine("  a pin's ContentJson: " + sample.Name);
            }
        }
        finally
        {
            http?.Dispose();
            await shell.StopAsync(CancellationToken.None);
            // Also after a failure, so the cells measured before it are kept.
            await File.WriteAllTextAsync(file!, report.ToString(), CancellationToken.None);
        }

        async Task RunManyAsync(Elsa.Workflows.Runtime.Core.Models.WorkflowExecutable[] executables, int count, int callers,
            System.Collections.Concurrent.ConcurrentBag<double>? latencies)
        {
            var remaining = count;
            var turn = -1;
            await Task.WhenAll(Enumerable.Range(0, callers).Select(async _ =>
            {
                while (Interlocked.Decrement(ref remaining) >= 0)
                {
                    var started = Stopwatch.GetTimestamp();
                    await RunAsync(executables[(int)((uint)Interlocked.Increment(ref turn) % (uint)executables.Length)]);
                    latencies?.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                }
            }));
        }

        async Task RunAsync(Elsa.Workflows.Runtime.Core.Models.WorkflowExecutable executable)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{executable.Identity.ArtifactId}/execute")
                { Content = JsonContent.Create(new { }) };
            request.Headers.Add("X-Fixture-Subject", "accepted");
            var sending = http!.SendAsync(request, token);
            if (await Task.WhenAny(sending, Task.Delay(TimeSpan.FromSeconds(20), token)) != sending)
                await DiagnoseAsync($"an Execute of {executable.Identity.ArtifactId} has not answered after 20 s");
            using var response = await sending;
            if (response.StatusCode != HttpStatusCode.OK)
            {
                var answer = await response.Content.ReadAsStringAsync(token);
                await DiagnoseAsync($"an Execute of {executable.Identity.ArtifactId} answered {(int)response.StatusCode}: {answer}");
                Assert.Fail($"Execute answered {(int)response.StatusCode}: {answer}");
            }
            var receipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
            var reference = Assert.IsType<string>(receipt.WorkflowExecutionId);
            // A first turn that committed the finished run says so; the harness then reads nothing.
            if (receipt.ActorStatus == nameof(Contract.ActorStatus.Finished)) return;
            var bound = EmbeddedTenant.Bind(Scope.Value);
            // The harness's own reads are not the workload: a waiting run is first read after its 50 ms timer.
            if (executable == waiting) await Task.Delay(60, token);
            var waited = Stopwatch.StartNew();
            var told = false;
            while (true)
            {
                var read = await reads!.GetAsync(bound, new(reference), token);
                if (read is { Header.Status: Contract.ActorStatus.Finished }) break;
                if (!told && waited.Elapsed > TimeSpan.FromSeconds(30))
                {
                    told = true;
                    await DiagnoseAsync($"run {reference} of {executable.Identity.ArtifactId} (receipt: outcome {receipt.PersistenceOutcome ?? "none"}, " +
                        $"status {receipt.ActorStatus ?? "none"}) has not finished after 30 s; it reads {read?.Header.Status.ToString() ?? "absent"}");
                }
                await Task.Delay(5, token);
            }
        }

        // A run that does not answer, answers other than 200 or does not finish: the group commit's state and what the
        // database's sessions are doing, appended to "<report>.diagnostics".
        async Task DiagnoseAsync(string what)
        {
            var text = new StringBuilder($"\n## {DateTimeOffset.UtcNow:O} {what}\n");
            text.AppendLine(CultureInfo.InvariantCulture,
                $"group commit {shell.GroupCommitCounts}, waiting {shell.GroupCommitWaiting}, owners holding partitions {shell.OwnersHoldingPartitions}");
            try
            {
                await using var connection = new Npgsql.NpgsqlConnection(database.ConnectionString);
                await connection.OpenAsync(CancellationToken.None);
                foreach (var session in await NamedRowsAsync(connection, """
                    SELECT concat_ws(' | ', pid, state, wait_event_type, wait_event, 'blocked by ' || nullif(pg_blocking_pids(pid)::text, '{}'),
                        'xact ' || round(extract(epoch FROM clock_timestamp() - xact_start) * 1000) || ' ms',
                        left(regexp_replace(query, '\s+', ' ', 'g'), 300)), 0::float8
                    FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid() AND state <> 'idle'
                    """))
                    text.AppendLine("  " + session.Name);
            }
            catch (Exception error) { text.AppendLine("  sessions unreadable: " + error.Message); }
            lock (report) File.AppendAllText(file + ".diagnostics", text.ToString());
        }

        async Task<Dictionary<string, (double Rows, double Bytes)>> TablesAsync(Npgsql.NpgsqlConnection connection) =>
            (await NamedRowsAsync(connection, """
                SELECT relname, n_tup_ins::float8, pg_total_relation_size(relid)::float8 FROM pg_stat_user_tables
                """)).ToDictionary(row => row.Name, row => (row.Values[0], row.Values[1]));

        async Task<List<double[]>> RowsAsync(Npgsql.NpgsqlConnection connection, string sql) =>
            [.. (await NamedRowsAsync(connection, "SELECT '', * FROM (" + sql + ") q")).Select(row => row.Values)];

        async Task<List<(string Name, double[] Values)>> NamedRowsAsync(Npgsql.NpgsqlConnection connection, string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await using var reader = await command.ExecuteReaderAsync(token);
            var rows = new List<(string, double[])>();
            while (await reader.ReadAsync(token))
                rows.Add((reader.GetString(0), [.. Enumerable.Range(1, reader.FieldCount - 1).Select(i => reader.IsDBNull(i) ? 0 : reader.GetDouble(i))]));
            return rows;
        }

        // A backend reports its function and table counters when a transaction ends at least a second after its last report,
        // or after 10 s idle outside a transaction (PGSTAT_MIN_INTERVAL and PGSTAT_IDLE_INTERVAL, PostgreSQL 17). So every
        // pending counter from before now has been reported once each other backend of the database is idle and has either
        // ended a transaction more than a second after now, or been idle for more than 11 s. Waits for that, up to 60 s.
        async Task<bool> FlushedAsync(Npgsql.NpgsqlConnection connection)
        {
            var boundary = await ScalarAsync<DateTime>(connection, "SELECT clock_timestamp()", token);
            var waited = Stopwatch.StartNew();
            while (waited.Elapsed < TimeSpan.FromSeconds(60))
            {
                await Task.Delay(TimeSpan.FromSeconds(1.5), token);
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid()
                        AND backend_type = 'client backend'
                        AND NOT (state = 'idle' AND (state_change > $1 + interval '1100 milliseconds' OR state_change < clock_timestamp() - interval '11 seconds'))
                    """;
                command.Parameters.Add(new Npgsql.NpgsqlParameter { Value = boundary, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.TimestampTz });
                if ((long)(await command.ExecuteScalarAsync(token))! == 0) return true;
            }
            return false;
        }

        async Task<long> ContainerCpuAsync(string name)
        {
            var start = new ProcessStartInfo("docker", ["exec", name, "cat", "/sys/fs/cgroup/cpu.stat"]) { RedirectStandardOutput = true };
            using var docker = Process.Start(start)!;
            var output = await docker.StandardOutput.ReadToEndAsync(token);
            await docker.WaitForExitAsync(token);
            return long.Parse(output.Split('\n').First(line => line.StartsWith("usage_usec ", StringComparison.Ordinal))["usage_usec ".Length..],
                CultureInfo.InvariantCulture);
        }
    }

    private static async Task<T> ScalarAsync<T>(Npgsql.NpgsqlConnection connection, string sql, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (T)(await command.ExecuteScalarAsync(token))!;
    }
}
