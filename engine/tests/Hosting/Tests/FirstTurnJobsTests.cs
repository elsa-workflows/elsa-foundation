using Elsa.Actors.Hosting;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Actors.Core;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>Background jobs that an Ephemeral workflow starts in its first turn, before the store has a row of the run.</summary>
public sealed class FirstTurnJobsTests
{
    [Theory]
    [InlineData("a", "b")]
    [InlineData("b", "a")]
    public async Task Parallel_jobs_join_on_Sqlite(string first, string second)
    {
        var directory = Directory.CreateTempSubdirectory("elsa-first-turn-jobs-").FullName;
        try { await RunAsync(Sqlite(directory), parallel: true, first, second); }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task Sequential_jobs_run_in_order_on_Sqlite()
    {
        var directory = Directory.CreateTempSubdirectory("elsa-first-turn-jobs-").FullName;
        try { await RunAsync(Sqlite(directory), parallel: false, "a", "b"); }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>With one database the start and its first turn share a transaction. With two they cannot.</summary>
    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(true, true, "a", "b")]
    [InlineData(true, true, "b", "a")]
    [InlineData(true, false, "a", "b")]
    [InlineData(false, true, "a", "b")]
    [InlineData(false, true, "b", "a")]
    [InlineData(false, false, "a", "b")]
    public async Task Jobs_run_on_PostgreSql(bool shared, bool parallel, string first, string second)
    {
        ServerTestDatabase.RequireServer();
        await using var runtime = await ServerTestDatabase.CreateAsync("first_turn_jobs", CancellationToken.None);
        await using var engine = shared ? null
            : await ServerTestDatabase.CreateAsync("first_turn_jobs_engine", CancellationToken.None);
        await RunAsync(new("host", runtime.ConnectionString, EngineDatabase: engine?.ConnectionString), parallel, first, second);
    }

    private static EngineWorkerClusterNode.Settings Sqlite(string directory) => new("host", $"Data Source={Path.Combine(directory, "runtime.db")};Pooling=False",
        Provider: "Sqlite", EngineDatabase: Path.Combine(directory, "engine.db"));

    private static async Task RunAsync(EngineWorkerClusterNode.Settings settings, bool parallel, string first, string second)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var receiver = await EngineWorkerClusterTests.HeldReceiver.StartAsync(() => TimeSpan.Zero, token);
        var workflow = parallel
            ? EngineWorkerClusterNode.ParallelJobs("jobs", receiver.Address, PersistenceMode.Ephemeral, "a", "b")
            : EngineWorkerClusterNode.SequentialJobs("jobs", receiver.Address, PersistenceMode.Ephemeral, "a", "b");
        await EngineWorkerClusterNode.PublishAsync(settings, [workflow], token);
        await using var app = EngineWorkerClusterNode.Build(settings);
        var shell = app.Services.GetRequiredService<EngineShellRuntime>();
        await shell.StartAsync(token);
        try
        {
            await app.StartAsync(token);
            Assert.Equal(settings is { Provider: null, EngineDatabase: null }, app.Services.GetRequiredService<EngineShellStorage>().AtomicFirstTurn);
            using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var receipt = await EngineWorkerClusterNode.ExecuteAsync(http, "jobs", token);
            Assert.Equal(nameof(ActorStatus.Running), receipt.ActorStatus);
            var read = await shell.ReadAsync(token);
            var (tenant, run) = (EmbeddedActorTenant.Bind(EngineWorkerClusterNode.Scope.Value), new ActorRef(receipt.WorkflowExecutionId!));

            await receiver.WaitForAsync(calls => calls.Length == (parallel ? 2 : 1));
            var revision = await RevisionAsync();
            receiver.Release(call => call.Branch == first);
            while (await RevisionAsync() == revision) await Task.Delay(20, token);
            Assert.DoesNotContain(receiver.Calls, call => call.Branch == "downstream");
            await receiver.WaitForAsync(calls => calls.Length == 2);
            receiver.Release(call => call.Branch == second);

            while ((await read.GetAsync(tenant, run, token))!.Header.Status == ActorStatus.Running) await Task.Delay(20, token);
            Assert.Equal(ActorStatus.Finished, (await read.GetAsync(tenant, run, token))!.Header.Status);
            var branches = receiver.Calls.Select(call => call.Branch);
            Assert.Equal(["a", "b", "downstream"], parallel ? branches.Order(StringComparer.Ordinal) : branches);

            async Task<long?> RevisionAsync() => (await read.TailAsync(tenant, run, cancellationToken: token)).JournalHeadRevision;
        }
        finally
        {
            receiver.ReleaseAll();
            await shell.StopAsync(CancellationToken.None);
        }
    }
}
