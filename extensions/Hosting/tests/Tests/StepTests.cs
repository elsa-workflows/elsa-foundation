using Elsa.Workflows;
using Xunit;

namespace Elsa.Hosting.Tests;

/// <summary>Runs one small workflow for each kind of step that a workflow written in C# can use.</summary>
public sealed class StepTests(StepTests.App app) : IClassFixture<StepTests.App>
{
    private static readonly Basket Basket = new(new Address("Ghent"), Discount: 20, [new("pens", 2), new("pads", 1)]);

    [Fact]
    public Task If_runs_the_branch_that_the_condition_selects() => ReturnsAsync<IfWorkflow>("needs approval");

    [Fact]
    public Task If_without_an_else_continues() => ReturnsAsync<IfWorkflow>("fine", Basket with { Discount = 5 });

    [Fact]
    public Task Switch_runs_the_matching_case() => ReturnsAsync<SwitchWorkflow>("by bike");

    [Fact]
    public Task Switch_runs_the_default_when_no_case_matches() => ReturnsAsync<SwitchWorkflow>("by post", Basket with { To = new Address("Rome") });

    [Fact]
    public Task Switch_can_match_an_empty_value() => ReturnsAsync<SwitchWorkflow>("no address", Basket with { To = new Address("") });

    [Fact]
    public Task A_workflow_goes_on_after_an_empty_case() => ReturnsAsync<AddressWorkflow>("no address, no delivery", Basket with { To = new Address("") });

    [Fact]
    public Task While_reads_what_its_body_changed() => ReturnsAsync<WhileWorkflow>("counted to 3");

    [Fact]
    public Task DoWhile_runs_the_body_before_it_checks() => ReturnsAsync<DoWhileWorkflow>("ran 1 time");

    [Fact]
    public Task For_gives_the_body_each_number() => ReturnsAsync<ForWorkflow>("135");

    [Fact]
    public Task ForEach_gives_the_body_each_item() => ReturnsAsync<ForEachWorkflow>("2 pens, 1 pads, ");

    [Fact]
    public Task ParallelForEach_gives_each_pass_its_own_item() => ReturnsAsync<ParallelForEachWorkflow>("2 pens, 1 pads, ");

    [Fact]
    public Task Nested_loops_keep_their_own_item() => ReturnsAsync<NestedForEachWorkflow>("a1 a2 b1 b2 ");

    [Fact]
    public Task Parallel_waits_for_all_branches() => ReturnsAsync<ParallelWorkflow>("in stock, 10 euro");

    [Fact]
    public Task An_expression_reads_an_activity_result() => ReturnsAsync<ActivityResultWorkflow>("A1 costs 30");

    [Fact]
    public Task A_variable_of_a_loop_body_starts_again_on_each_pass() => ReturnsAsync<BodyVariableWorkflow>("new new ");

    [Fact]
    public async Task An_activity_in_a_loop_takes_the_item_and_returns_a_value()
    {
        var result = await app.Runner.RunAsync<TotalWorkflow, Basket, decimal>(Basket, CancellationToken.None);
        Assert.Equal(30m, result.Output);
    }

    [Fact]
    public async Task A_workflow_can_have_no_result()
    {
        var result = await app.Runner.RunAsync<NoResultWorkflow, Basket>(Basket, CancellationToken.None);
        Assert.Equal(WorkflowRunStatus.Completed, result.Status);
    }

    [Fact]
    public async Task Classes_need_no_namespace()
    {
        var parcel = new Parcel(ParcelSize.Small, new ParcelAddress("Ghent"));
        var result = await app.Runner.RunAsync<ParcelWorkflow, Parcel, ParcelAddress>(parcel, CancellationToken.None);
        Assert.Equal(parcel.To, result.Output);
    }

    private async Task ReturnsAsync<TWorkflow>(string expected, Basket? basket = null) where TWorkflow : WorkflowDefinition<Basket, string>
    {
        var result = await app.Runner.RunAsync<TWorkflow, Basket, string>(basket ?? Basket, CancellationToken.None);
        Assert.Null(result.Fault);
        Assert.Equal(expected, result.Output);
    }

    public sealed class App : IAsyncLifetime
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("elsa-hosting-");
        private TestApp? _app;

        public IWorkflowRunner Runner => _app!.Runner;

        public async Task InitializeAsync()
        {
            _app = new TestApp(elsa => elsa
                .UseSqlite($"Data Source={Path.Combine(_directory.FullName, "steps.db")}")
                .ApplyMigrationsAtStart()
                .AddActivity<PriceOrder>()
                .AddWorkflow<IfWorkflow>()
                .AddWorkflow<SwitchWorkflow>()
                .AddWorkflow<AddressWorkflow>()
                .AddWorkflow<WhileWorkflow>()
                .AddWorkflow<DoWhileWorkflow>()
                .AddWorkflow<ForWorkflow>()
                .AddWorkflow<ForEachWorkflow>()
                .AddWorkflow<ParallelForEachWorkflow>()
                .AddWorkflow<NestedForEachWorkflow>()
                .AddWorkflow<ParallelWorkflow>()
                .AddWorkflow<ActivityResultWorkflow>()
                .AddWorkflow<BodyVariableWorkflow>()
                .AddActivity<PriceLine>()
                .AddWorkflow<TotalWorkflow>()
                .AddWorkflow<NoResultWorkflow>()
                .AddActivity<RouteParcel>()
                .AddWorkflow<ParcelWorkflow>());
            await _app.StartAsync(CancellationToken.None);
        }

        public async Task DisposeAsync()
        {
            if (_app is not null)
                await _app.DisposeAsync();
            _directory.Delete(recursive: true);
        }
    }
}
