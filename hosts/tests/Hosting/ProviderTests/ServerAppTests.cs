using Elsa.Hosting.Tests;
using DotNet.Testcontainers.Containers;
using Testcontainers.MsSql;
using Testcontainers.MySql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Elsa.Hosting.ProviderTests;

public sealed class PostgreSqlAppTests() : ServerAppTests<PostgreSqlContainer>(
    new PostgreSqlBuilder("postgres:17-alpine").WithCommand("-c", "max_connections=300").Build())
{
    protected override ElsaBuilder UseDatabase(ElsaBuilder elsa) => elsa.UsePostgreSql(Database.GetConnectionString());
}

public sealed class SqlServerAppTests() : ServerAppTests<MsSqlContainer>(new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-CU18-ubuntu-22.04").Build())
{
    protected override ElsaBuilder UseDatabase(ElsaBuilder elsa) =>
        elsa.UseSqlServer(Database.GetConnectionString().Replace("Database=master", "Database=app", StringComparison.Ordinal));

    protected override Task PrepareAsync() => Database.ExecScriptAsync(
        "CREATE DATABASE app; ALTER DATABASE app SET READ_COMMITTED_SNAPSHOT ON; ALTER DATABASE app SET ALLOW_SNAPSHOT_ISOLATION ON;");
}

public sealed class MySqlAppTests() : ServerAppTests<MySqlContainer>(
    new MySqlBuilder("mysql:8.4.11@sha256:85b9bf2e29cf836ecb8c2a15a935d4ba0c606631dff1dd79531a11983c638f2a").WithCommand("--max-connections=300").Build())
{
    protected override ElsaBuilder UseDatabase(ElsaBuilder elsa) => elsa.UseMySql(Database.GetConnectionString());
}

/// <summary>Several instances of an app share one database. One class runs at a time, because the answer of the workflow is the same for all apps.</summary>
[Collection(nameof(ChangingWorkflow))]
public abstract class ServerAppTests<TDatabase>(TDatabase database) : IAsyncLifetime where TDatabase : IContainer
{
    private const int Instances = 4;

    protected TDatabase Database => database;

    public async Task InitializeAsync()
    {
        await database.StartAsync();
        await PrepareAsync();
    }

    public Task DisposeAsync() => database.DisposeAsync().AsTask();

    protected abstract ElsaBuilder UseDatabase(ElsaBuilder elsa);

    protected virtual Task PrepareAsync() => Task.CompletedTask;

    [Fact]
    public async Task Instances_that_migrate_and_start_at_the_same_moment_publish_one_version_and_all_run_it()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        // The second round is a new release of the app. The third releases nothing new.
        foreach (var answer in new[] { "first", "second", "second" })
        {
            ChangingWorkflow.Answer = answer;
            await UseInstancesAsync(apps => Task.WhenAll(apps.Select(app => Task.Run(() => app.MigrateElsaAsync(token), token))));
            await UseInstancesAsync(async apps =>
            {
                await Task.WhenAll(apps.Select(app => Task.Run(() => app.StartAsync(token), token)));

                var runs = await Task.WhenAll(Enumerable.Range(0, 20).Select(run =>
                    apps[run % Instances].Runner.RunAsync<ChangingWorkflow, OrderRequest, string>(new("A-1", 1), cancellationToken: token)));
                var order = await apps[0].Runner.RunAsync<OrderWorkflow, OrderRequest, OrderResult>(new("A-1", 3), cancellationToken: token);

                Assert.All(runs, run => Assert.Equal((WorkflowRunStatus.Completed, answer), (run.Status, run.Output)));
                Assert.Equal(new OrderResult("A-1", 30m), order.Output);
            });
        }
    }

    [Fact]
    public async Task While_a_new_release_starts_an_instance_of_the_old_release_keeps_running_workflows()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = deadline.Token;
        await using (var migrating = CreateApp())
            await migrating.MigrateElsaAsync(token);
        ChangingWorkflow.Answer = "old";
        await using var oldRelease = CreateApp();
        await oldRelease.StartAsync(token);
        ChangingWorkflow.Answer = "new";
        await using var newRelease = CreateApp();
        Assert.Equal("old", await RunAsync(oldRelease));

        var starting = newRelease.StartAsync(token);
        var answers = new List<string?>();
        while (!starting.IsCompleted)
            answers.Add(await RunAsync(oldRelease));
        await starting;

        Assert.All(answers, answer => Assert.True(answer is "old" or "new", answer));
        Assert.Equal("new", await RunAsync(oldRelease));

        async Task<string?> RunAsync(TestApp app) =>
            (await app.Runner.RunAsync<ChangingWorkflow, OrderRequest, string>(new("A-1", 1), cancellationToken: token)).Output;
    }

    private async Task UseInstancesAsync(Func<TestApp[], Task> use)
    {
        var apps = Enumerable.Range(0, Instances).Select(_ => CreateApp()).ToArray();
        try { await use(apps); }
        finally
        {
            foreach (var app in apps)
                await app.DisposeAsync();
        }
    }

    private TestApp CreateApp() => new(elsa => UseDatabase(elsa)
        .AddActivity<PriceOrder>()
        .AddWorkflow<OrderWorkflow>()
        .AddWorkflow<ChangingWorkflow>());
}
