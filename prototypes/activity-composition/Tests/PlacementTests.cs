using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Graph.Design;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using Innovation.ActivityComposition.Foundation;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Innovation.ActivityComposition.Tests.Example;

namespace Innovation.ActivityComposition.Tests;

public sealed class PlacementTests
{
    private static ActivityNode End(string id) => Leaf(id, "complete-v1");

    [Theory]
    [InlineData("root", 1)]
    [InlineData("nested", 1)]
    [InlineData("unreachable", 1)]
    [InlineData("multiple", 3)]
    [InlineData("ordinary", 0)]
    [InlineData("unresolved", 0)]
    public async Task Compare_to_the_registered_workflow_validator(string scenario, int count)
    {
        var root = scenario switch
        {
            "root" => End("root"),
            "nested" => Steps(Leaf("log", "write-v1"), Steps(End("exit"))),
            "unreachable" => Branch(End("hidden"), condition: false),
            "multiple" => Steps(End("first"), Branch(End("left"), End("right"))),
            "ordinary" => Steps(Leaf("write", "write-v1")),
            "unresolved" => Leaf("missing", "unknown-version"),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        var catalog = Catalog();
        var structures = Structures();
        var services = new ServiceCollection();
        services.AddSingleton<IActivityDefinitionLookup>(catalog);
        services.AddSingleton(structures);
        new GraphActivitiesDesignFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var validator = Assert.Single(scope.ServiceProvider.GetServices<IDraftValidator>());
        var baseline = (await validator.Validate(new Draft(root), CancellationToken.None)).ToArray();

        var projection = await new ActivityProjection(structures, catalog).ReadAsync(root);
        var check = CompletePlacement.Check(new Placement(projection, new Context()));
        var actual = CompletePlacement.Diagnostics(check).ToArray();
        Assert.Equal(scenario == "unresolved", check.Incomplete.Count > 0);
        Assert.Equal(count, baseline.Length);
        Assert.Equal(baseline, actual);
        Assert.Equal(baseline.Any(BlocksPublication), actual.Any(BlocksPublication));
    }

    private static bool BlocksPublication(ValidationError error) => error.Severity == ValidationSeverities.Error;

    [Fact]
    public async Task Reusable_graph_supplies_the_boundary_at_any_depth()
    {
        var root = await new ActivityProjection(Structures(), Catalog()).ReadAsync(Steps(Branch(End("exit"))));
        var graph = new Placement(root, new Context().Provide(CompletePlacement.Boundary, "graph"));
        Assert.Empty(CompletePlacement.Check(graph).Missing);
        Assert.Equal("graph", graph.Walk().Last().Context.Resolve(CompletePlacement.Boundary));
    }

    [Fact]
    public async Task Suppression_and_shadowing_are_local_to_each_slot()
    {
        var root = await new ActivityProjection(Structures(), Catalog()).ReadAsync(
            Steps(Branch(Leaf("inner", "write-v1"), Leaf("hidden", "write-v1")), Leaf("sibling", "write-v1")));
        var scope = new Placement(root, new Context().Provide("scope", "outer"));
        var resolved = scope.Walk((parent, child) => child.Slot switch
        {
            "If.Then" => parent.Context.Provide("scope", "inner"),
            "If.Else" => parent.Context.Suppress("scope"),
            _ => parent.Context
        }).ToDictionary(item => item.Activity.Node.NodeId, item => item.Context.Resolve("scope"));

        Assert.Equal("inner", resolved["inner"]);
        Assert.Null(resolved["hidden"]);
        Assert.Equal("outer", resolved["sibling"]);
    }

    private sealed class Draft(ActivityNode root) : IWorkflowDefinitionDraft
    {
        public string Id => "draft";
        public string WorkflowDefinitionId => "workflow";
        public WorkflowDefinitionState State { get; } = new([], root, [], [], null);
        public DateTimeOffset CreatedAt => DateTimeOffset.UnixEpoch;
        public DateTimeOffset LastModifiedAt => DateTimeOffset.UnixEpoch;
    }
}
