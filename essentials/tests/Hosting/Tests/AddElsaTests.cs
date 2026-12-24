using System.Diagnostics;
using Elsa.Persistence.EntityFramework;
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
    public async Task A_request_can_have_properties_of_types_that_no_activity_takes()
    {
        var request = new ShipmentRequest(new("Utrecht"), Shipping.Express, Fallback: null, [new("Breda")], [Shipping.Standard]);
        for (var start = 0; start < 2; start++)
        {
            await using var app = await StartAsync(elsa => elsa.AddWorkflow<ShipmentWorkflow>());

            var result = await app.Runner.RunAsync<ShipmentWorkflow, ShipmentRequest, Address>(request, Token);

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

        var result = await app.Runner.RunAsync<WaitingWorkflow, OrderRequest, string>(new("A-1", 1), Token);

        Assert.Equal(WorkflowRunStatus.Suspended, result.Status);
    }

    [Fact]
    public async Task After_a_restart_a_changed_workflow_runs_its_new_code()
    {
        foreach (var answer in new[] { "first", "first", "second", "first" })
        {
            ChangingWorkflow.Answer = answer;
            await using var app = await StartAsync(elsa => elsa.AddWorkflow<ChangingWorkflow>());

            var result = await app.Runner.RunAsync<ChangingWorkflow, OrderRequest, string>(new("A-1", 1), Token);

            Assert.Equal(answer, result.Output);
        }
    }

    [Fact]
    public async Task By_default_an_app_does_not_start_before_its_database_is_migrated()
    {
        await using (var unmigrated = Build(ElsaSchemaMode.ValidateOnly, elsa => elsa.AddWorkflow<WaitingWorkflow>()))
            await Assert.ThrowsAsync<EfPendingMigrationsException>(() => unmigrated.StartAsync(Token));

        await using (var migrating = Build(ElsaSchemaMode.ValidateOnly, elsa => elsa.AddWorkflow<WaitingWorkflow>()))
            await migrating.MigrateElsaAsync(Token);

        await using var app = Build(ElsaSchemaMode.ValidateOnly, elsa => elsa.AddWorkflow<WaitingWorkflow>());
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
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddElsa(elsa => elsa.UseEmbedded().UseSqlite(connectionString)));

    [Fact]
    public void AddElsa_says_what_is_missing()
    {
        Assert.Contains("UseEmbedded", Refusal(elsa => elsa.UseSqlite("Data Source=app.db")), StringComparison.Ordinal);
        Assert.Contains("UseSqlite", Refusal(elsa => elsa.UseEmbedded()), StringComparison.Ordinal);
        Assert.Contains("once", Refusal(elsa => elsa.UseEmbedded().UseSqlite("Data Source=app.db").UsePostgreSql("Host=db")), StringComparison.Ordinal);

        var services = new ServiceCollection().AddElsa(elsa => elsa.UseEmbedded().UseSqlite("Data Source=app.db"));
        Assert.Throws<InvalidOperationException>(() => services.AddElsa(elsa => elsa.UseEmbedded().UseSqlite("Data Source=app.db")));

        static string Refusal(Action<ElsaBuilder> configure) =>
            Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddElsa(configure)).Message;
    }

    [Fact]
    public async Task The_HelloElsa_sample_runs()
    {
        var start = new ProcessStartInfo("dotnet", [Path.Join(AppContext.BaseDirectory, "HelloElsa.dll")])
        {
            WorkingDirectory = _directory.FullName,
            RedirectStandardOutput = true
        };
        using var sample = Process.Start(start)!;
        var output = await sample.StandardOutput.ReadToEndAsync(Token);
        await sample.WaitForExitAsync(Token);

        Assert.Equal(0, sample.ExitCode);
        Assert.Contains("Completed: Hello, Ada!", output, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        _deadline.Dispose();
        _directory.Delete(recursive: true);
    }

    private Task<WorkflowRunResult<OrderResult>> RunOrderAsync(TestApp app, OrderRequest request) =>
        app.Runner.RunAsync<OrderWorkflow, OrderRequest, OrderResult>(request, Token);

    private async Task<TestApp> StartAsync(Action<ElsaBuilder> configure)
    {
        var app = Build(ElsaSchemaMode.ApplyMigrations, configure);
        await app.StartAsync(Token);
        return app;
    }

    private TestApp Build(ElsaSchemaMode schemaMode, Action<ElsaBuilder> configure) => new(elsa => configure(elsa
        .UseEmbedded(options => options.SchemaMode = schemaMode)
        .UseSqlite($"Data Source={Path.Join(_directory.FullName, "app.db")};Pooling=False")));
}
