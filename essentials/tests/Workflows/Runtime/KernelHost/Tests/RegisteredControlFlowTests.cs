using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Native = Kernel.Native;
using Contract = Kernel.Foundation.Contracts;
using If = Elsa.Activities.If.Activities.If;
using Switch = Elsa.Activities.Switch.Activities.Switch;
using SequenceActivity = Elsa.Activities.Sequence.Activities.Sequence;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class RegisteredControlFlowTests
{
    [Fact]
    public async Task Installed_sequence_and_if_keep_the_selected_wait_and_local_variable()
    {
        var note = Variable("message", "Message", "initial");
        var then = Node("wait", Types.Event, [Literal("EventName", "continue", "String")]);
        var otherwise = WriteLine("else", Literal("text", "wrong branch"));
        var decision = Node("condition", "Elsa.If", [Literal("Condition", true, "Boolean")],
            Structure(If.StructureKind, new { then = "wait", @else = "else" }),
            [Slot(If.ThenSlotName, then), Slot(If.ElseSlotName, otherwise)]);
        var sequence = Node("root", Types.Sequence,
            structure: Structure(SequenceActivity.StructureKind, new { activities = new[] { "condition", "after" }, variables = new[] { note } }),
            slots: [Slot(SequenceActivity.ActivitiesSlotName, decision, WriteLine("after", VariableRead("text", "message", "root")))]);
        using var services = RegisteredParallelTests.Host.BuildServices();
        using var output = new StringWriter();
        var (model, workflow) = BuildModel(sequence, services, output);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Root.Type);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Nodes["condition"].Type);
        var waiting = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Single(waiting.Native.Waits);
        Assert.Empty(output.ToString());

        var resumed = await waiting.DeliverAsync(model, Deliver("continue"));
        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
        Assert.Equal("initial" + Environment.NewLine, output.ToString());
        Assert.DoesNotContain("else", resumed.Native.Results.Keys);
    }

    [Theory]
    [InlineData("4.2.0", Switch.StructureSchemaVersion, "MatchAny", "Notify|Approved")]
    [InlineData("4.1.0", Switch.LegacyStructureSchemaVersion, null, "Approved")]
    public async Task Installed_switch_keeps_its_order_and_pinned_schema_across_a_wait(
        string version, string schemaVersion, string? mode, string expected)
    {
        RuntimeInputBinding[] inputs = mode is null
            ? [Literal("Value", "Approved", "String")]
            : [Literal("Value", "Approved", "String"), Literal("Notify", true, "Boolean")];
        var root = Node("observer", "Tests.ObserveOutcomes", descriptorType: Activities.ActivityRegistry.CatalogConsumer,
            slots: [Slot("Steps", Node("switch", "Elsa.Switch", inputs,
                Structure(Switch.StructureKind, new
                {
                    mode,
                    cases = new[]
                    {
                        new { match = "Notify", conditionInputKey = mode is null ? null : "Notify", activity = (string?)null },
                        new { match = "Approved", conditionInputKey = (string?)null, activity = (string?)"wait" }
                    }
                }, schemaVersion),
                [Slot(Switch.CaseSlotName("Approved"), Node("wait", Types.Event, [Literal("EventName", "continue", "String")]))],
                version: version))]);
        using var services = RegisteredParallelTests.Host.BuildServices();
        var (model, workflow) = BuildModel(root, services);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Nodes["switch"].Type);
        var waiting = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Single(waiting.Native.Waits);
        var resumed = await waiting.DeliverAsync(model, Deliver("continue"));

        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
        Assert.Equal(expected, resumed.Native.Results["observer"]!["selection"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("Elsa.While", "elsa.while.structure", "While.Body", 0)]
    [InlineData("Elsa.Do", "elsa.do.structure", "Do.Body", 1)]
    public async Task Installed_conditional_loops_keep_their_distinct_first_pass_rules(string type, string kind, string slot, int count)
    {
        var root = Node("loop", type, [Literal("Condition", false, "Boolean")], Structure(kind, new { body = "body" }),
            [Slot(slot, WriteLine("body", Literal("text", "pass")))]);
        using var services = RegisteredParallelTests.Host.BuildServices();
        using var output = new StringWriter();
        var (model, workflow) = BuildModel(root, services, output);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Root.Type);

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(count == 1 ? "pass" + Environment.NewLine : "", output.ToString());
    }

    [Theory]
    [InlineData("Elsa.For", "elsa.for.structure", "For.Body", "index", 3, "4")]
    [InlineData("Elsa.ForEach", "elsa.foreach.structure", "ForEach.Body", "currentItem", 2, "\"last\"")]
    public async Task Installed_counted_loops_publish_iteration_values_and_finish_the_expected_passes(
        string type, string kind, string slot, string variable, int count, string result)
    {
        RuntimeInputBinding[] inputs = variable == "index"
            ? [Literal("Start", 0, "Int32"), Literal("End", 5, "Int32"), Literal("Step", 2, "Int32")]
            : [Literal("Collection", new[] { "first", "last" }, "Object"), Literal("ExposeIndex", false, "Boolean")];
        var root = Node("loop", type, inputs, Structure(kind, new { body = "body" }),
            [Slot(slot, SetOutput("body", "last", VariableRead("value", variable, "loop")))]);
        using var services = RegisteredParallelTests.Host.BuildServices();
        var (model, workflow) = BuildModel(root, services);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Root.Type);

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(count, Entries(turn, "c:", "body"));
        Assert.Equal(result, turn.Output!["last"]!.ToJsonString());
    }

    [Fact]
    public async Task An_installed_loop_stops_after_a_nested_incident_without_adding_an_incident()
    {
        var body = Sequence("body", Node("fault", Types.Fault,
                [Literal("code", "test.nested", "String"), Literal("message", "Nested fault", "String")]),
            WriteLine("after-fault", Literal("text", "body finished")));
        var loop = Node("loop", Types.While, [Literal("Condition", true, "Boolean")],
            Structure("elsa.while.structure", new { body = "body" }), [Slot("While.Body", body)]);
        var root = Sequence("root", loop, WriteLine("after-loop", Literal("text", "continued")));
        using var services = RegisteredParallelTests.Host.BuildServices();
        using var output = new StringWriter();
        var (model, workflow) = BuildModel(root, services, output, continueWithIncidents: true);

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(1, Entries(turn, "i:", "fault"));
        Assert.Equal(1, Entries(turn, "f:", "loop"));
        Assert.Equal(0, Entries(turn, "i:", "loop"));
        Assert.Equal(0, Entries(turn, "c:", "loop"));
        Assert.Equal("body finished" + Environment.NewLine + "continued" + Environment.NewLine, output.ToString());
    }

    private static int Entries(NativeTurn turn, string kind, string node) => turn.Recorded.Count(entry =>
        entry.ValueKind == JsonValueKind.String && entry.GetString() is { } line &&
        line.StartsWith(kind, StringComparison.Ordinal) && line.EndsWith(":" + node, StringComparison.Ordinal));

    private static Contract.Message Deliver(string name) =>
        new($"event:{name}", Native.NativeKinds.Resume, JsonSerializer.Serialize(new Native.ResumeStimulus(name, null)));

    private static (Native.NativeExecutionModel Model, Native.Workflow Workflow) BuildModel(ExecutableNode root,
        IServiceProvider services, TextWriter? output = null, bool continueWithIncidents = false)
    {
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var definition = continueWithIncidents
            ? WithIncidentStrategy(Executable(root), IncidentStrategyBuiltIns.ContinueWithIncidentsReference)
            : Executable(root);
        var workflow = NativeExecutableMapper.Map(definition, KernelHostCapabilities.All, null, activityRegistry: registry);
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            ConsoleOutput = output,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });
        return (model, workflow);
    }
}
