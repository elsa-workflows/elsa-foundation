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

    private static Contract.Message Deliver(string name) =>
        new($"event:{name}", Native.NativeKinds.Resume, JsonSerializer.Serialize(new Native.ResumeStimulus(name, null)));

    private static (Native.NativeExecutionModel Model, Native.Workflow Workflow) BuildModel(ExecutableNode root,
        IServiceProvider services, TextWriter? output = null)
    {
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var workflow = NativeExecutableMapper.Map(Executable(root), KernelHostCapabilities.All, null, activityRegistry: registry);
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow), new FixtureNativeOptions
        {
            ConsoleOutput = output,
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });
        return (model, workflow);
    }
}
