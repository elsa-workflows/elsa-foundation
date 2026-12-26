using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Expressions;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Primitives.Models;
using Elsa.Workflows.Engine.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Model;
using Native = Elsa.Workflows.Engine.Model;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// #6796: spec 1221's commit rule on an engine host, for the shapes the engine runs. acme.count-approvals keeps a
/// count of approvals in a workflow variable, and two parallel branches each update it.
/// </summary>
public sealed class VariableWriteLifecycleEngineTests
{
    [Fact]
    public async Task Two_branches_that_read_wait_and_write_one_variable_keep_the_last_write_and_warn_of_the_lost_update()
    {
        // Each branch's step reads count (its event name is built from it), waits for its event, and captures the
        // event's payload into count. Both read version 0. The first write applies on a current base; the second is
        // built on a stale base: it applies, the last write wins, and its step records the lost update (FR-009, FR-011).
        var model = Model(Parallel(Waits("a"), Waits("b")));
        var started = await Start(model);
        Assert.Equal(Contract.ActorStatus.Running, started.Status);

        var first = await started.DeliverAsync(model.Model, Resume("a-0", 5));
        var second = await first.DeliverAsync(model.Model, Resume("b-0", 7));

        Assert.Equal(Contract.ActorStatus.Finished, second.Status);
        Assert.Equal(7, second.Output!["count"]!.GetValue<int>());
        Assert.Empty(Warnings(first));
        var warning = Assert.Single(Warnings(second));
        Assert.Equal("wait-b", warning.GetProperty("Node").GetString());
        Assert.Equal("variable.lost-update", warning.GetProperty("Code").GetString());
        Assert.Equal("Warning", warning.GetProperty("Severity").GetString());
        var details = warning.GetProperty("Details");
        Assert.Equal(("Count", "0", "1"), (details.GetProperty("variable").GetString(), details.GetProperty("baseVersion").GetString(),
            details.GetProperty("currentVersion").GetString()));
        Assert.Equal("wait-a", details.GetProperty("overwrittenWriter").GetString());
        Assert.Equal(
            "Variable 'Count' was written on version 0, which another step ('wait-a') replaced with version 1 before this write. " +
            "This write applied over it (the last write wins).",
            warning.GetProperty("Message").GetString());
    }

    [Fact]
    public async Task Two_branches_that_read_and_write_one_variable_without_waiting_lose_no_update()
    {
        // FR-021: an engine turn runs one step at a time, from its inputs to its commit, so the second branch reads the
        // first branch's write. ADR 0092's example: both take count and write count + 1, and the result is 2.
        var turn = await Start(Model(Parallel(Increments("a"), Increments("b"))));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(2, turn.Output!["count"]!.GetValue<int>());
        Assert.Empty(Warnings(turn));
    }

    [Fact]
    public async Task A_blind_write_after_another_branchs_write_is_no_lost_update()
    {
        // FR-009: a writer that never read the variable writes blind, and the last commit wins without a warning.
        var model = Model(Parallel(Waits("a"), BlindWaits("b")));
        var started = await Start(model);

        var first = await started.DeliverAsync(model.Model, Resume("a-0", 5));
        var second = await first.DeliverAsync(model.Model, Resume("b", 7));

        Assert.Equal(7, second.Output!["count"]!.GetValue<int>());
        Assert.Empty(Warnings(second));
    }

    [Fact]
    public async Task A_step_after_its_branchs_own_write_reads_that_write_and_does_not_warn()
    {
        // FR-007 on the engine: a step writes a variable at most once (a Set, or its captures as it completes), and a
        // later step reads afresh. The branch increments count, then waits and captures into it: the wait's base is the
        // branch's own write, so its write is on a current base.
        var model = Model(Sequence("root", Increments("first"), Waits("a"), SetOutput("out", "count", VariableRead("Value", "count"))));
        var started = await Start(model);

        var resumed = await started.DeliverAsync(model.Model, Resume("a-1", 9));

        Assert.Equal(9, resumed.Output!["count"]!.GetValue<int>());
        Assert.Empty(Warnings(resumed));
    }

    [Fact]
    public async Task Under_Fault_a_write_on_a_stale_read_whose_value_changed_faults_the_step_and_writes_nothing()
    {
        // FR-012: an engineer set wait-b to Fault through the design API. wait-a's write changed count after wait-b read
        // it, so wait-b faults with the lost update, and count keeps wait-a's value.
        var model = Model(Parallel(Waits("a"), Waits("b", fault: true)));
        var started = await Start(model);

        var first = await started.DeliverAsync(model.Model, Resume("a-0", 5));
        var second = await first.DeliverAsync(model.Model, Resume("b-0", 7));

        Assert.Equal(Contract.ActorStatus.Faulted, second.Status);
        Assert.Contains(second.Recorded, entry => entry.ValueKind == JsonValueKind.Object && entry.GetProperty("Kind").GetInt32() == 4 && entry.GetProperty("Node").GetString() == "wait-b");
        var fault = (JsonObject)second.Output!;
        Assert.Equal("variable.lost-update", (string?)fault["Code"]);
        Assert.Equal(
            "Variable 'Count' was read on version 0, which another step ('wait-a') replaced with version 1 before this step wrote it. " +
            "This step is strict about read-modify-write, so it faulted and none of its writes applied. A retry keeps the values this step read, so it would fault the same way.",
            (string?)fault["Message"]);
        Assert.Equal(5, Values(second)["Count"]!.GetValue<int>());
        Assert.Empty(Warnings(second));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_value_that_moved_and_came_back_warns_by_default_and_applies_under_Fault(bool fault)
    {
        // FR-009: wait-b reads count at 0; meanwhile another branch sets it to 1 and back to 0. By default only versions
        // decide, so the write warns. Under Fault the value is compared: it came back, so the write applies quietly.
        var model = Model(Parallel(Waits("b", fault), Sequence("moves", Set("up", "count", Literal("Value", 1, "Int32")), Set("back", "count", Literal("Value", 0, "Int32")))));
        var started = await Start(model);

        var resumed = await started.DeliverAsync(model.Model, Resume("b-0", 7));

        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
        Assert.Equal(7, resumed.Output!["count"]!.GetValue<int>());
        if (fault) Assert.Empty(Warnings(resumed));
        else Assert.Equal("back", Assert.Single(Warnings(resumed)).GetProperty("Details").GetProperty("overwrittenWriter").GetString());
    }

    private static ExecutableNode Parallel(ExecutableNode first, ExecutableNode second) => Sequence("root",
        Node("branches", Types.Parallel,
            structure: Structure("elsa.parallel.structure", new
            {
                branches = new[] { new { name = "first", activity = first.ExecutableNodeId }, new { name = "second", activity = second.ExecutableNodeId } }
            }),
            slots: [Slot($"Parallel.Branch[first]", first), Slot($"Parallel.Branch[second]", second)]),
        SetOutput("out", "count", VariableRead("Value", "count")));

    // An Event step whose name reads count ("a-0" while count is 0), and whose payload is captured into count.
    private static ExecutableNode Waits(string branch, bool fault = false) => Node($"wait-{branch}", Types.Event,
        [Expression("EventName", "JavaScript", $"'{branch}-' + variables.Count", "String", parameters: CountRead)], captures: [Capture("Payload", "Count")],
        metadata: fault ? new Dictionary<string, string> { [RuntimeMetadataKeys.LostUpdateMode] = RuntimeMetadataKeys.LostUpdateModeFault } : null);

    // An Event step that does not read count, and whose payload is captured into it.
    private static ExecutableNode BlindWaits(string branch) => Node($"wait-{branch}", Types.Event,
        [Literal("EventName", branch, "String")], captures: [Capture("Payload", "Count")]);

    // A Set of count to count + 1.
    private static ExecutableNode Increments(string branch) => Set($"increment-{branch}", "count",
        Expression("Value", "JavaScript", "variables.Count + 1", "Int32", parameters: CountRead));

    private static readonly IReadOnlyDictionary<string, ExpressionParameterBinding> CountRead =
        new Dictionary<string, ExpressionParameterBinding> { ["variables.Count"] = new VariableExpressionParameterBinding(WorkflowScope, "count", ExpressionParameterSurfaces.Variables) };

    private static (NativeExecutionModel Model, Workflow Workflow) Model(ExecutableNode root)
    {
        var workflow = MapShipped(Executable(root,
            new RuntimeVariableDeclaration("count", "Count", new ValueTypeDescriptor("Int32"), SavedInline, Literal("Count", 0, "Int32"))));
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        var provider = services.BuildServiceProvider();
        return (new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            Expressions = new PortableNativeExpressions(() => (provider, new MappedRunTests.NoLifetime()), new MappedRunTests.Warnings()),
            UseStructuralJournal = true
        }), workflow);
    }

    private static Task<NativeTurn> Start((NativeExecutionModel Model, Workflow Workflow) run) => NativeTurn.StartAsync(run.Model, run.Workflow);

    private static Contract.Message Resume(string eventName, int payload) =>
        new($"resume-{eventName}", NativeKinds.Resume, JsonSerializer.Serialize(new ResumeStimulus(eventName, payload)));

    private static Dictionary<string, JsonNode?> Values(NativeTurn turn) => ((NativeState)turn.State).Variables;

    private static JsonElement[] Warnings(NativeTurn turn) =>
        [.. turn.Recorded.Where(entry => entry.ValueKind == JsonValueKind.Object && entry.GetProperty("Kind").GetInt32() == 7)];
}
