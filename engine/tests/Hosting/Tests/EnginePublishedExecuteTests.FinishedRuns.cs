using System.Net.Http.Json;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed partial class EnginePublishedExecuteTests
{
    // A run gets its end time before its transaction commits, so an outside reader that goes on from the last end time it saw can miss one.
    // website/docs/essentials/archive-finished-runs.md tells such a reader what to do.
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task PostgreSql_lists_a_run_that_ended_earlier_after_one_that_ended_later()
    {
        const long commitLock = 47;
        ServerTestDatabase.RequirePostgreSql();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var first = await OneNodeHost.StartAsync("finished_runs", atomicAdmission: true, [Line("slow"), Line("quick")], token, owners: 2);
        await using var second = await first.AddNodeAsync(token);
        // Each node has two owners. The one of the slow run will wait for its commit, and the others end the runs of their partitions.
        while (await first.QueryAsync(engine => engine.PartitionRows().Where(partition => partition.Owner != null).Select(partition => partition.Owner).Distinct().CountAsync(token)) < 4)
            await Task.Delay(50, token);
        // PostgreSQL runs a deferred trigger inside COMMIT, so a run of the slow workflow has its end time and nobody sees it yet.
        await ServerTestDatabase.ExecuteAsync(first.Database.ConnectionString, $"""
            CREATE FUNCTION wait_in_commit() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN PERFORM pg_advisory_xact_lock({commitLock}); RETURN NULL; END $$;
            CREATE CONSTRAINT TRIGGER wait_in_commit AFTER INSERT OR UPDATE ON "elsa_engine_actor_list" DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW WHEN (NEW."EndedAt" IS NOT NULL AND NEW."Labels"::text LIKE '%slow%') EXECUTE FUNCTION wait_in_commit();
            """, token);
        await using var gate = ServerTestDatabase.Connect(first.Database.ConnectionString);
        await gate.OpenAsync(token);
        await GateAsync($"SELECT pg_advisory_lock({commitLock})");

        var slow = first.SendAsync(HttpMethod.Post, "/runtime/workflows/executables/slow/execute", token);
        while (await GateAsync("SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database()) AND objid = " + commitLock) is 0L)
            await Task.Delay(10, token);
        await Task.Delay(5, token);
        var quick = Task.WhenAll(Enumerable.Range(0, 16).Select(_ => second.StartRunAsync(token)));
        WorkflowInstanceSummaryView? newest;
        while ((newest = (await ReadFinishedAsync(from: null)).FirstOrDefault()) is null) await Task.Delay(10, token);

        await GateAsync($"SELECT pg_advisory_unlock({commitLock})");
        using var answer = await slow;
        var late = Assert.IsType<WorkflowExecutionStartDispatchView>(await answer.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token)).WorkflowExecutionId!;
        await first.WaitForEndAsync(late, token);
        await quick;

        Assert.DoesNotContain(await ReadFinishedAsync(newest.CompletedAt), run => run.WorkflowExecutionId == late);
        Assert.Contains(await ReadFinishedAsync(newest.CompletedAt - TimeSpan.FromMinutes(1)), run => run.WorkflowExecutionId == late);

        static WorkflowExecutable Line(string name) =>
            ExecutableOf(name, name, Sequence("sequence", WriteLine("line", Literal("text", name))));

        async Task<object?> GateAsync(string sql)
        {
            await using var command = gate.CreateCommand();
            command.CommandText = sql;
            return await command.ExecuteScalarAsync(token);
        }

        async Task<IReadOnlyCollection<WorkflowInstanceSummaryView>> ReadFinishedAsync(DateTimeOffset? from)
        {
            using var response = await second.SendAsync(HttpMethod.Get,
                "/runtime/workflows/instances/page?status=Completed" + (from is { } time ? "&from=" + Uri.EscapeDataString(time.ToString("O")) : null), token);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<WorkflowInstanceListView>(token))!.Items;
        }
    }
}
