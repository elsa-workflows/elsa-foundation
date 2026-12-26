using Elsa.Workflows.Engine.Serving;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Hosting;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>Which published workflows may run their first burst on the local owner before the run is recorded.</summary>
public sealed class EngineFirstBurstGateTests
{
    private static bool Admits(ExecutableNode root) =>
        EnginePublishedRunDispatcher.IsOwnerFirstBurst(MapShipped(Executable(root, Variable("v-name", "name"))));

    [Fact]
    public void Three_shipped_activities_have_no_effect_and_only_a_delay_waits_on_nothing_but_a_timer()
    {
        var shipped = FixtureActivityRegistry(EngineHostCapabilities.All).All.Select(registration => registration.Descriptor).ToArray();

        Assert.Equal([Types.Parallel, Types.Sequence, Types.WriteLine], shipped.Where(activity => activity.EffectFree).Select(activity => activity.Type).Order());
        Assert.Equal([Types.Delay], shipped.Where(activity => activity.WaitsOnTimerOnly).Select(activity => activity.Type));
    }

    [Fact]
    public void Activities_without_effects_and_with_literal_inputs_are_admitted()
    {
        Assert.True(Admits(Sequence("root", Line("one", "first"), Line("two", "second"))));
        Assert.True(Admits(Parallel("fork", Line("left", "l"), Line("right", "r"))));
        Assert.True(Admits(Sequence("root", Parallel("fork", Sequence("branch", Line("deep", "d")), Line("flat", "f")))));
        Assert.True(Admits(Sequence("empty")));
        Assert.True(Admits(Line("null-text", null)));
    }

    [Fact]
    public void Any_other_activity_keeps_the_workflow_out()
    {
        var wait = Node("wait", Types.Event, [Literal("EventName", "ready", "String"), Literal("CanStartWorkflow", false, "Boolean")]);
        Assert.False(Admits(Sequence("root", Line("one", "first"), wait)));
        Assert.False(Admits(Parallel("fork", Line("left", "l"), wait)));
        Assert.False(Admits(Node("loop", Types.While, [Literal("Condition", true, "Boolean")], Structure("elsa.while.structure", new { body = "body" }),
            [Slot("While.Body", Line("body", "again"))])));
        Assert.False(Admits(Node("lines", Types.WriteLines, [Literal("Lines", new[] { "a", "b" })])));
    }

    [Fact]
    public void A_delay_with_a_literal_duration_is_admitted()
    {
        Assert.True(Admits(Sequence("root", Line("before", "b"), Delay("wait"), Line("after", "a"))));
        Assert.True(Admits(Delay("only")));
        // The gate does not count timers. A burst that arms two is refused by the owner and recorded by durable admission.
        Assert.True(Admits(Parallel("fork", Delay("left"), Delay("right"))));
        Assert.False(Admits(Sequence("root", Node("wait", Types.Delay, [VariableRead("Duration", "v-name")]))));
    }

    [Fact]
    public void An_input_that_is_not_a_short_literal_keeps_the_workflow_out()
    {
        Assert.False(Admits(WriteLine("variable", VariableRead("text", "v-name"))));
        Assert.False(Admits(WriteLine("expression", Expression("text", "JavaScript", "'text'", "String"))));
        Assert.False(Admits(WriteLine("object", Literal("text", new { text = "nested" }))));
        Assert.False(Admits(WriteLine("array", Literal("text", new[] { "a" }))));
        Assert.True(Admits(Line("long", new string('x', 4_096))));
        Assert.False(Admits(Line("longer", new string('x', 4_097))));
        // A literal that is not a string is measured by its JSON text.
        Assert.True(Admits(WriteLine("number", Literal("text", JsonNode.Parse("1" + new string('0', 4_095))))));
        Assert.False(Admits(WriteLine("long-number", Literal("text", JsonNode.Parse("1" + new string('0', 4_096))))));
    }

    [Fact]
    public void More_than_32_nodes_keep_the_workflow_out()
    {
        ExecutableNode Lines(int count) => Sequence("root", [.. Enumerable.Range(0, count).Select(index => Line("line-" + index, "text"))]);
        Assert.True(Admits(Lines(31)));
        Assert.False(Admits(Lines(32)));
    }

    private static ExecutableNode Line(string id, string? text) => WriteLine(id, Literal("text", text, "String"));

    private static ExecutableNode Delay(string id) => Node(id, Types.Delay, [Literal("Duration", "00:00:01", "TimeSpan")]);

    private static ExecutableNode Parallel(string id, params ExecutableNode[] branches) => Node(id, Types.Parallel,
        structure: Structure("elsa.parallel.structure", new { branches = branches.Select(branch => new { name = branch.ExecutableNodeId, activity = branch.ExecutableNodeId }) }),
        slots: [.. branches.Select(branch => Slot($"Parallel.Branch[{branch.ExecutableNodeId}]", branch))]);
}
