using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>Which published workflows may run their first turn before anything of the run is stored.</summary>
public sealed class EngineFirstBurstGateTests
{
    private static readonly ExecutableNode Wait = Node("wait", Types.Event, [Literal("EventName", "ready", "String")]);

    private static bool Admits(ExecutableNode root, RuntimeVariableDeclaration? variable = null) => MapShipped(
        Executable(root, variable ?? Variable("v-name", "name")), EngineHostCapabilities.All with { HasStorageDriver = _ => true }).CanRunBeforeRecord;

    [Fact]
    public void A_workflow_that_only_changes_its_own_state_is_admitted()
    {
        Assert.True(Admits(Sequence("root", Parallel("fork", Line("left"), Line("right")), Line("last"))));
        Assert.True(Admits(WriteLine("expression", Expression("text", "JavaScript", "'text'", "String"))));
        Assert.True(Admits(Sequence("root", Set("set", "v-name", Literal("value", "changed")), WriteLine("variable", VariableRead("text", "v-name")))));
    }

    [Fact]
    public void A_workflow_that_waits_or_asks_for_a_background_job_is_admitted()
    {
        Assert.True(Admits(Sequence("root", Wait, Node("delay", Types.Delay, [Literal("Duration", "00:00:01", "TimeSpan")]))));
        Assert.True(MapRegisteredHttp(Executable(SendHttp("send", [Literal("Url", "https://partner.example", "Uri")]))).CanRunBeforeRecord);
    }

    [Fact]
    public void One_activity_that_may_not_run_twice_keeps_the_workflow_out()
    {
        Assert.False(Admits(Sequence("root", Line("one"), RunScript("script"))));
        Assert.False(Admits(Parallel("fork", Line("left"), Sequence("deep", RunScript("script")))));
    }

    [Fact]
    public void An_activity_that_starts_another_workflow_keeps_the_workflow_out() =>
        Assert.False(Admits(Sequence("root", Line("one"), Node("child", Types.Dispatch, [Literal("WorkflowDefinitionId", "child", "String")]))));

    [Fact]
    public void A_variable_that_another_store_keeps_keeps_the_workflow_out() =>
        Assert.False(Admits(Line("one"), StoredVariable("acme", "v-name", "name")));

    private static ExecutableNode Line(string id) => WriteLine(id, Literal("text", "line", "String"));

    private static ExecutableNode RunScript(string id) => Node(id, Types.RunJavaScript, [Literal("Script", "1", "String")]);

    private static ExecutableNode Parallel(string id, params ExecutableNode[] branches) => Node(id, Types.Parallel,
        structure: Structure("elsa.parallel.structure", new { branches = branches.Select(branch => new { name = branch.ExecutableNodeId, activity = branch.ExecutableNodeId }) }),
        slots: [.. branches.Select(branch => Slot($"Parallel.Branch[{branch.ExecutableNodeId}]", branch))]);
}
