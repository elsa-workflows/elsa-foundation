using Elsa.ActorFoundation.Hosting;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Kernel.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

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
    [SkippableTheory]
    [InlineData(true, true, "a", "b")]
    [InlineData(true, true, "b", "a")]
    [InlineData(true, false, "a", "b")]
    [InlineData(false, true, "a", "b")]
    [InlineData(false, true, "b", "a")]
    [InlineData(false, false, "a", "b")]
    public async Task Jobs_run_on_PostgreSql(bool shared, bool parallel, string first, string second)
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(KernelPublishedExecuteTests.SharedDatabase)),
            KernelPublishedExecuteTests.SharedDatabaseRequired);
        await using var runtime = await KernelPublishedExecuteTests.SharedPostgresDatabase.CreateAsync("first_turn_jobs", CancellationToken.None);
        await using var kernel = shared ? null
            : await KernelPublishedExecuteTests.SharedPostgresDatabase.CreateAsync("first_turn_jobs_kernel", CancellationToken.None);
        await RunAsync(new("host", runtime.ConnectionString, KernelDatabase: kernel?.ConnectionString), parallel, first, second);
    }

    private static KernelWorkerClusterNode.Settings Sqlite(string directory) => new("host", $"Data Source={Path.Combine(directory, "runtime.db")};Pooling=False",
        Provider: "Sqlite", KernelDatabase: Path.Combine(directory, "kernel.db"));

    private static async Task RunAsync(KernelWorkerClusterNode.Settings settings, bool parallel, string first, string second)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var receiver = await KernelWorkerClusterTests.HeldReceiver.StartAsync(() => TimeSpan.Zero, token);
        var workflow = parallel
            ? KernelWorkerClusterNode.ParallelJobs("jobs", receiver.Address, PersistenceMode.Ephemeral, "a", "b")
            : KernelWorkerClusterNode.SequentialJobs("jobs", receiver.Address, PersistenceMode.Ephemeral, "a", "b");
        await KernelWorkerClusterNode.PublishAsync(settings, [workflow], token);
        await using var app = KernelWorkerClusterNode.Build(settings);
        var shell = app.Services.GetRequiredService<KernelShellRuntime>();
        await shell.StartAsync(token);
        try
        {
            await app.StartAsync(token);
            Assert.Equal(settings is { Provider: "PostgreSql", KernelDatabase: null }, app.Services.GetRequiredService<KernelShellStorage>().AtomicFirstTurn);
            using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var receipt = await KernelWorkerClusterNode.ExecuteAsync(http, "jobs", token);
            Assert.Equal(nameof(ActorStatus.Running), receipt.ActorStatus);
            var read = await shell.ReadAsync(token);
            var (tenant, run) = (EmbeddedTenant.Bind(KernelWorkerClusterNode.Scope.Value), new ActorRef(receipt.WorkflowExecutionId!));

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
