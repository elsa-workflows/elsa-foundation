extern alias ActivityKit;

using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Flowchart.Internal;
using Elsa.Activities.Flowchart.Internal.Policies;
using Elsa.Activities.Flowchart.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Contract = global::Elsa.Activities;
using FlowchartActivity = Elsa.Activities.Flowchart.Activities.Flowchart;
using Kit = ActivityKit::Elsa.Activities.Testing;

namespace Elsa.Activities.Flowchart.Tests;

public sealed class FlowchartConformanceTests
{
    [Fact]
    public async Task Retry_uses_the_exact_active_occurrence_when_the_same_node_runs_twice()
    {
        string[] children = ["fork", "left", "right", "merge"];
        var executable = FlowchartExecutableNodes.Create("concurrent-retry", children,
            [Edge("fork", "left"), Edge("fork", "right"), Edge("left", "merge"), Edge("right", "merge")],
            startNodeId: "fork",
            nodeMetadata: new Dictionary<string, FlowchartNodeMetadata> { ["merge"] = new(FlowchartPolicyKinds.Merge) });
        var services = new ServiceCollection();
        new ActivitiesFlowchartFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registration = Assert.Single(scope.ServiceProvider.GetServices<Contract.ActivityRegistration>());
        var prepared = Assert.IsType<StructuralPreparation>(provider.GetRequiredService<IStructuralStartEntryProvider>().Prepare(executable));
        var inputs = new Kit.CompositeInputs(new Dictionary<string, IReadOnlyList<string>>
            { [FlowchartActivity.ActivitiesSlotName] = children }, new Dictionary<string, JsonElement>(), prepared.Structure);
        var context = new Contract.ActivityExecutionContext("run", "flowchart", "", 0, "effect");
        FlowchartActivity Create() => Assert.IsType<FlowchartActivity>(registration.Create(scope.ServiceProvider));

        await Kit.ActivityConformance.Check(new Kit.ActivityScenario<FlowchartActivity>(Create, run =>
        {
            Assert.Null(run.StartComposite(context, inputs));
            Assert.Null(run.CompleteChild(context, inputs, Completed(Assert.Single(run.Running))));
            foreach (var branch in new[] { "left", "right" })
                Assert.Null(run.CompleteChild(context, inputs, Completed(Assert.Single(run.Running, child => child.Child == branch))));
            Assert.Equal(2, run.Running.Count);
            var first = run.Running[0];
            var second = run.Running[1];
            Assert.Equal(("merge", "merge"), (first.Child, second.Child));
            var tag = first.Tag!.Split('|');
            Assert.NotEqual(tag[0], second.Tag!.Split('|')[0]);
            Assert.Equal(run.State?.GetRawText(), run.PrepareRetry(first)?.GetRawText());
            Assert.Equal(run.State?.GetRawText(), run.PrepareRetry(second)?.GetRawText());
            Assert.Null(run.PrepareRetry(first with { Tag = null }));
            Assert.Null(run.PrepareRetry(first with { Child = "left" }));
            Assert.Null(run.PrepareRetry(first with { Tag = $"{tag[0]}|wrong-scope" }));
            Assert.Null(run.PrepareRetry(first with { Tag = $"{tag[0]}|{tag[1]}|wrong-iteration" }));

            var stored = JsonNode.Parse(run.State!.Value.GetRawText())!.AsObject();
            var engine = (stored["engine"] ?? stored).AsObject();
            var paths = engine["executionPaths"]!.AsArray();
            var path = Assert.Single(paths, value => value!["executionPathId"]!.GetValue<string>() == tag[0])!.AsObject();
            var original = path.DeepClone();
            var position = paths.IndexOf(path);
            path["status"] = (int)Kernel.Graph.Models.ExecutionPathStatus.Canceled;
            Assert.Null(Create().PrepareRetry(JsonSerializer.SerializeToElement(stored), first));
            paths[position] = original;
            paths.Add(original.DeepClone());
            Assert.Null(Create().PrepareRetry(JsonSerializer.SerializeToElement(stored), first));

            Assert.Null(run.CompleteChild(context, inputs, Completed(first)));
            Assert.Equal(second, Assert.Single(run.Running));
            Assert.Null(run.PrepareRetry(first));
            Assert.Equal(run.State?.GetRawText(), run.PrepareRetry(second)?.GetRawText());
            Assert.Equal("Done", run.CompleteChild(context, inputs, Completed(second))?.Outcome);
            return Task.CompletedTask;
        }));
    }

    [Theory]
    [InlineData("left", "right", 0)]
    [InlineData("right", "left", 0)]
    [InlineData("left", "right", 1)]
    [InlineData("right", "left", 1)]
    public async Task Split_branches_join_once_after_replaying_the_saved_state(string firstToFinish, string lastToFinish, int storedVersion)
    {
        string[] children = ["fork", "left", "right", "join", "successor"];
        var executable = FlowchartExecutableNodes.Create("split-join", children,
            [Edge("fork", "left"), Edge("fork", "right"), Edge("left", "join"), Edge("right", "join"), Edge("join", "successor")],
            startNodeId: "fork");
        var services = new ServiceCollection();
        new ActivitiesFlowchartFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registration = Assert.Single(scope.ServiceProvider.GetServices<Contract.ActivityRegistration>());
        var prepared = Assert.IsType<StructuralPreparation>(provider.GetRequiredService<IStructuralStartEntryProvider>().Prepare(executable));
        var inputs = new Kit.CompositeInputs(new Dictionary<string, IReadOnlyList<string>>
            { [FlowchartActivity.ActivitiesSlotName] = children }, new Dictionary<string, JsonElement>(), prepared.Structure);
        var context = new Contract.ActivityExecutionContext("run", "flowchart", "", 0, "effect");

        FlowchartActivity Create() => Assert.IsType<FlowchartActivity>(registration.Create(scope.ServiceProvider));

        Assert.Equal(1, Create().StateVersion);
        await Kit.ActivityConformance.Check(new Kit.ActivityScenario<FlowchartActivity>(Create, run =>
        {
            Assert.Null(run.StartComposite(context, inputs));
            var fork = Assert.Single(run.Running);
            Assert.Equal("fork", fork.Child);
            Assert.Null(run.CompleteChild(context, inputs, Completed(fork)));
            Assert.Equal(["left", "right"], run.Running.Select(child => child.Child));
            var first = Assert.Single(run.Running, child => child.Child == firstToFinish);
            var last = Assert.Single(run.Running, child => child.Child == lastToFinish);

            Assert.Null(run.CompleteChild(context, inputs, Completed(first)));
            Assert.Equal(last, Assert.Single(run.Running));
            var checkpoint = Assert.IsType<JsonElement>(run.State);
            Assert.Equal(JsonValueKind.Object, checkpoint.ValueKind);
            var refused = Assert.Throws<Contract.ActivityStateVersionException>(() => run.MigrateState(2, checkpoint));
            Assert.Equal("activity.state.version.unsupported", refused.Fault.Code);
            run.MigrateState(storedVersion, checkpoint);
            Assert.True(JsonElement.DeepEquals(checkpoint, Assert.IsType<JsonElement>(run.State)));

            Assert.Null(run.CompleteChild(context, inputs, Completed(last)));
            var join = Assert.Single(run.Running);
            Assert.Equal("join", join.Child);
            var joinedState = Assert.IsType<JsonElement>(run.State);
            Assert.Equal(1, joinedState.GetProperty("firings").GetProperty("join|-").GetInt32());
            Assert.Equal(joinedState.GetRawText(), run.PrepareRetry(join)?.GetRawText());
            Assert.Null(run.PrepareRetry(last));
            var iteration = Create().IterationOf(joinedState, join);
            Assert.Equal("^join#1", iteration);

            Assert.Null(run.CompleteChild(context, inputs, Completed(join)));
            var successor = Assert.Single(run.Running);
            Assert.Equal("successor", successor.Child);
            Assert.Equal(iteration, Create().IterationOf(run.State, successor));
            Assert.Equal("Done", run.CompleteChild(context, inputs, Completed(successor))?.Outcome);
            Assert.Empty(run.Running);
            return Task.CompletedTask;
        }));
    }

    private static FlowchartConnection Edge(string source, string target) => new(new(source, "Done"), new(target));

    private static Contract.ChildCompleted Completed(Contract.ChildActivation child) =>
        new(child.Activation, child.Child, "Done", null, child.Tag);
}
