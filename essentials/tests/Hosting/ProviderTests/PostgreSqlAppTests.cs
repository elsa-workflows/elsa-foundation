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
                    apps[run % Instances].Runner.RunAsync<ChangingWorkflow, OrderRequest, string>(new("A-1", 1), token)));
                var order = await apps[0].Runner.RunAsync<OrderWorkflow, OrderRequest, OrderResult>(new("A-1", 3), token);

                Assert.All(runs, run => Assert.Equal((WorkflowRunStatus.Completed, answer), (run.Status, run.Output)));
                Assert.Equal(new OrderResult("A-1", 30m), order.Output);
            });
        }
    }

    private async Task UseInstancesAsync(Func<TestApp[], Task> use)
    {
        var apps = Enumerable.Range(0, Instances).Select(_ => new TestApp(elsa => elsa
            .UseEmbedded()
            .UsePostgreSql(_database.GetConnectionString())
            .AddActivity<PriceOrder>()
            .AddWorkflow<OrderWorkflow>()
            .AddWorkflow<ChangingWorkflow>())).ToArray();
        try { await use(apps); }
        finally
        {
            foreach (var app in apps)
                await app.DisposeAsync();
        }
    }
}
