using Elsa.Hosting.Tests;
using Testcontainers.PostgreSql;
using Xunit;

namespace Elsa.Hosting.ProviderTests;

public sealed class PostgreSqlAppTests : IAsyncLifetime
{
    private const int Instances = 4;

    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:17-alpine").WithCommand("-c", "max_connections=300").Build();

    public Task InitializeAsync() => _database.StartAsync();

    public Task DisposeAsync() => _database.DisposeAsync().AsTask();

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

    private TestApp CreateApp() => new(elsa => elsa
        .UsePostgreSql(_database.GetConnectionString())
        .AddActivity<PriceOrder>()
        .AddWorkflow<OrderWorkflow>()
        .AddWorkflow<ChangingWorkflow>());
}
