using System.Diagnostics;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Hosting.Tests;

public sealed class AddElsaTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("elsa-hosting-");
    private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(60));

    private CancellationToken Token => _deadline.Token;

    [Fact]
    public async Task A_workflow_takes_a_request_uses_an_app_service_and_returns_a_typed_result()
    {
        await using var app = await StartAsync(elsa => elsa.AddActivity<PriceOrder>().AddWorkflow<OrderWorkflow>());

        var result = await RunOrderAsync(app, new("A-1", 3));
        var discounted = await RunOrderAsync(app, new("A-1", 3, "SAVE"));

        Assert.Equal((WorkflowRunStatus.Completed, new OrderResult("A-1", 30m)), (result.Status, result.Output));
        Assert.Equal(new OrderResult("A-1", 29m), discounted.Output);
    }

    [Fact]
    public async Task An_activity_class_needs_no_attributes()
    {
        await using var app = await StartAsync(elsa => elsa.AddActivity<PrintLabel>().AddWorkflow<LabelWorkflow>());

        var result = await app.Runner.RunAsync<LabelWorkflow, OrderRequest, string>(new("A-1", 1), cancellationToken: Token);

        Assert.Equal((WorkflowRunStatus.Completed, "2 x A-1 on A6, Express"), (result.Status, result.Output));
    }

    [Fact]
    public async Task Activities_from_a_source_need_no_class_each()
    {
        await using var app = await StartAsync(elsa => elsa.AddActivitySource<Calculations>().AddWorkflow<CalculationWorkflow>());

        var result = await app.Runner.RunAsync<CalculationWorkflow, OrderRequest, int>(new("A-1", 3), cancellationToken: Token);

        Assert.Equal((WorkflowRunStatus.Completed, 70), (result.Status, result.Output));
    }

    [Fact]
    public async Task A_request_can_have_properties_of_types_that_no_activity_takes()
    {
        var request = new ShipmentRequest(new("Utrecht"), Shipping.Express, Fallback: null, [new("Breda")], [Shipping.Standard]);
        for (var start = 0; start < 2; start++)
        {
            await using var app = await StartAsync(elsa => elsa.AddWorkflow<ShipmentWorkflow>());

            var result = await app.Runner.RunAsync<ShipmentWorkflow, ShipmentRequest, Address>(request, cancellationToken: Token);

            Assert.Equal((WorkflowRunStatus.Completed, new Address("Utrecht")), (result.Status, result.Output));
        }
    }

    [Fact]
    public async Task A_workflow_whose_activity_throws_ends_as_faulted_with_the_reason()
    {
        await using var app = await StartAsync(elsa => elsa.AddActivity<PriceOrder>().AddWorkflow<OrderWorkflow>());

        var result = await RunOrderAsync(app, new("A-1", 0));

        Assert.Equal(WorkflowRunStatus.Faulted, result.Status);
        Assert.Null(result.Output);
        Assert.Contains("An order needs a quantity.", result.Fault, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_workflow_that_waits_for_an_event_is_returned_as_suspended()
    {
        await using var app = await StartAsync(elsa => elsa.AddWorkflow<WaitingWorkflow>());

        var result = await app.Runner.RunAsync<WaitingWorkflow, OrderRequest, string>(new("A-1", 1), cancellationToken: Token);

        Assert.Equal(WorkflowRunStatus.Suspended, result.Status);
    }

    [Fact]
    public async Task A_singleton_workflow_does_not_start_beside_its_active_run()
    {
        await using var app = await StartAsync(elsa => elsa.AddWorkflow<SingletonWorkflow>());

        var first = await app.Runner.RunAsync<SingletonWorkflow, OrderRequest>(new("A-1", 1), cancellationToken: Token);
        var second = await app.Runner.RunAsync<SingletonWorkflow, OrderRequest>(new("A-2", 1), cancellationToken: Token);

        Assert.Equal(WorkflowRunStatus.Suspended, first.Status);
        Assert.Equal((WorkflowRunStatus.AlreadyRunning, first.RunId), (second.Status, second.RunId));
    }

    [Fact]
    public async Task A_workflow_can_use_an_activation_strategy_of_the_app()
    {
        await using var app = await StartAsync(elsa => elsa.AddActivationStrategy<OnePerCustomer>().AddWorkflow<OnePerCustomerWorkflow>());

        Assert.Equal(WorkflowRunStatus.Suspended, await StartForAsync("ada-1"));
        Assert.Equal(WorkflowRunStatus.AlreadyRunning, await StartForAsync("ada-2"));
        Assert.Equal(WorkflowRunStatus.Suspended, await StartForAsync("grace-1"));
        await Assert.ThrowsAsync<WorkflowExecutableStartRejectedException>(() => StartForAsync(null));

        async Task<WorkflowRunStatus> StartForAsync(string? correlationId) =>
            (await app.Runner.RunAsync<OnePerCustomerWorkflow, OrderRequest>(new("A-1", 1), correlationId, Token)).Status;
    }

    [Fact]
    public async Task An_app_without_the_activation_strategy_of_a_workflow_does_not_start()
    {
        var refusal = await Assert.ThrowsAnyAsync<Exception>(() => StartAsync(elsa => elsa.AddWorkflow<OnePerCustomerWorkflow>()));

        Assert.Contains($"'{OnePerCustomer.Name}'", refusal.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task After_a_restart_a_changed_workflow_runs_its_new_code()
    {
        foreach (var answer in new[] { "first", "first", "second", "first" })
        {
            ChangingWorkflow.Answer = answer;
            await using var app = await StartAsync(elsa => elsa.AddWorkflow<ChangingWorkflow>());

            var result = await app.Runner.RunAsync<ChangingWorkflow, OrderRequest, string>(new("A-1", 1), cancellationToken: Token);

            Assert.Equal(answer, result.Output);
        }
    }

    [Fact]
    public async Task By_default_an_app_does_not_start_before_its_database_is_migrated()
    {
        await using (var unmigrated = Build(elsa => elsa.AddWorkflow<WaitingWorkflow>()))
            await Assert.ThrowsAsync<EfPendingMigrationsException>(() => unmigrated.StartAsync(Token));

        await using (var migrating = Build(elsa => elsa.AddWorkflow<WaitingWorkflow>()))
            await migrating.MigrateElsaAsync(Token);

        await using var app = Build(elsa => elsa.AddWorkflow<WaitingWorkflow>());
        await app.StartAsync(Token);
    }

    [Fact]
    public async Task A_workflow_that_was_not_added_is_refused_by_name()
    {
        await using var app = await StartAsync(elsa => elsa.AddWorkflow<WaitingWorkflow>());

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => RunOrderAsync(app, new("A-1", 1)));

        Assert.Contains("AddWorkflow<OrderWorkflow>()", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Data Source=:memory:")]
    [InlineData("Data Source=app;Mode=Memory;Cache=Shared")]
    [InlineData("Data Source=file:app.db")]
    [InlineData("Data Source=")]
    [InlineData("Data Source=app.db;Password=secret")]
    public void UseSqlite_refuses_a_database_that_is_not_a_plain_file(string connectionString) =>
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddElsa(elsa => elsa.UseSqlite(connectionString)));

    [Fact]
    public void AddElsa_says_what_is_missing()
    {
        Assert.Contains("UseSqlite", Refusal(_ => { }), StringComparison.Ordinal);
        Assert.Contains("once", Refusal(elsa => elsa.UseSqlite("Data Source=app.db").UsePostgreSql("Host=db")), StringComparison.Ordinal);

        var services = new ServiceCollection().AddElsa(elsa => elsa.UseSqlite("Data Source=app.db"));
        Assert.Throws<InvalidOperationException>(() => services.AddElsa(elsa => elsa.UseSqlite("Data Source=app.db")));

        static string Refusal(Action<ElsaBuilder> configure) =>
            Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddElsa(configure)).Message;
    }

    [Fact]
    public async Task A_secret_for_an_input_that_is_not_marked_as_a_credential_is_refused_at_start()
    {
        await using var app = Build(elsa => elsa.ApplyMigrationsAtStart().AddActivity<PrintLabel>().AddWorkflow<SecretLabelWorkflow>());

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync(Token));

        Assert.Contains("[ActivityInput(IsCredential = true)]", refused.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_HelloElsa_sample_runs() =>
        Assert.Contains("Completed: Hello, Ada!", await RunSampleAsync("HelloElsa"), StringComparison.Ordinal);

    [Fact]
    public async Task The_ApiActivities_sample_calls_with_a_secret_and_goes_on_after_a_restart()
    {
        var output = await RunSampleAsync("ApiActivities");

        Assert.Matches("(?s)Price: 12\\.5.*Suspended.*ORDER-1 is on its way with TRACK-1", output);

        var databases = _directory.GetFiles();
        Assert.NotEmpty(databases);
        Assert.All(databases, database =>
            Assert.DoesNotContain("s3cret-shop-key", File.ReadAllText(database.FullName), StringComparison.Ordinal));
    }

    private async Task<string> RunSampleAsync(string name)
    {
        var start = new ProcessStartInfo("dotnet", [Path.Join(AppContext.BaseDirectory, $"{name}.dll")])
        {
            WorkingDirectory = _directory.FullName,
            RedirectStandardOutput = true
        };
        using var sample = Process.Start(start)!;
        var output = await sample.StandardOutput.ReadToEndAsync(Token);
        await sample.WaitForExitAsync(Token);

        Assert.Equal(0, sample.ExitCode);
        return output;
    }

    public void Dispose()
    {
        _deadline.Dispose();
        _directory.Delete(recursive: true);
    }

    private Task<WorkflowRunResult<OrderResult>> RunOrderAsync(TestApp app, OrderRequest request) =>
        app.Runner.RunAsync<OrderWorkflow, OrderRequest, OrderResult>(request, cancellationToken: Token);

    private async Task<TestApp> StartAsync(Action<ElsaBuilder> configure)
    {
        var app = Build(elsa => configure(elsa.ApplyMigrationsAtStart()));
        await app.StartAsync(Token);
        return app;
    }

    private TestApp Build(Action<ElsaBuilder> configure) => new(elsa => configure(elsa
        .UseSqlite($"Data Source={Path.Join(_directory.FullName, "app.db")};Pooling=False")));
}
