using System.Text.Json.Nodes;
using Elsa.Expressions;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Engine.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// #7141: a memory-only variable holds its value for one burst. A checkpoint inside the burst keeps it; once the workflow
/// waits, or the process loses it, the next burst starts from the declared default. No checkpoint holds the value.
/// </summary>
public sealed class MemoryOnlyValueTests
{
    private const string Memory = WellKnownRuntimeDurableValueStorageDrivers.Memory;

    [Theory]
    [InlineData(Modes.Balanced, false)]
    [InlineData(Modes.Balanced, true)]
    [InlineData(Modes.Durable, false)]
    [InlineData(Modes.Durable, true)]
    public async Task A_value_lasts_through_its_burst_and_the_next_burst_starts_from_the_default(string mode, bool restarts)
    {
        var run = await BurstRun.StartAsync(mode, Sequence("root",
                Set("assign", "total", Literal("value", 15, "Int32")),
                SetOutput("before", "before", VariableRead("value", "total")),
                Wait(),
                SetOutput("after", "after", VariableRead("value", "total"))),
            StoredVariable(Memory, "total", "Total", 0, "Int32"));

        var finished = await run.ResumeWaitAsync(restarts);

        Assert.Equal(15, finished.Output!["before"]!.GetValue<int>());
        Assert.Equal(0, finished.Output["after"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_burst_that_takes_more_than_one_turn_keeps_the_value()
    {
        var run = await BurstRun.StartAsync(Modes.Balanced, new() { ActivitiesPerTurn = 1 }, Sequence("root",
                Set("assign", "total", Literal("value", 15, "Int32")),
                WriteLine("between", Literal("text", "between")),
                SetOutput("after", "after", VariableRead("value", "total"))),
            StoredVariable(Memory, "total", "Total", 0, "Int32"));

        Assert.True(run.Checkpoints.Count > 1);
        Assert.Equal(15, run.Turn.Output!["after"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(Modes.Balanced)]
    [InlineData(Modes.Durable)]
    public async Task No_checkpoint_holds_a_value_that_an_activity_produced_and_a_later_step_read(string mode)
    {
        const string canary = "canary-7141";
        var run = await BurstRun.StartAsync(mode, Sequence("root",
                Node("wait", Types.Event, [Literal("EventName", "acme.paid", "String")], captures: [Capture("Payload", "Card")],
                    metadata: Strict),
                WriteLine("read", VariableRead("text", "card")),
                WriteLine("read-result", Result("text", "wait", "Payload")),
                Node("wait-again", Types.Event, [VariableRead("EventName", "next")])),
            StoredVariable(Memory, "card", "Card", "none", "String"), Variable("next", "Next", "acme.paid", "String"));

        await run.ResumeWaitAsync(payload: canary);

        Assert.Equal([canary, canary], run.Lines);
        Assert.All(run.Checkpoints, checkpoint => Assert.DoesNotContain(canary, checkpoint, StringComparison.Ordinal));
        Assert.All(run.Checkpoints, checkpoint => Assert.DoesNotContain("\"Card\"", checkpoint, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Modes.Balanced)]
    [InlineData(Modes.Durable)]
    public async Task A_later_step_of_the_burst_reads_a_result_that_a_variable_took_whole(string mode)
    {
        var run = await BurstRun.StartAsync(mode, Sequence("root",
                Node("produce", Types.Inline, [Literal("Expression", "whole", "String")], captures: [Capture("$result", "Card")]),
                WriteLine("between", Literal("text", "between")),
                WriteLine("read-result", Result("text", "produce", "$result"))),
            StoredVariable(Memory, "card", "Card", null));

        Assert.Equal(["between", "whole"], run.Lines);
    }

    [Theory]
    [InlineData(Memory)]
    [InlineData(RememberingStorageDriver.Key)]
    public async Task A_captured_part_of_a_result_leaves_the_rest_of_the_result_readable_after_a_wait(string storage)
    {
        const string canary = "canary-7141";
        var run = await BurstRun.StartAsync(Modes.Balanced, new() { Drivers = [new RememberingStorageDriver()] }, Sequence("root",
                Customer(new { contact = new { name = canary, email = "ada@acme.test" } }, [Capture("Name", "Name")]),
                Wait(),
                WriteLine("email", Result("text", "customer", "Email"))),
            StoredVariable(storage, "name", "Name", null, "String"));

        await run.ResumeWaitAsync(restarts: true);

        Assert.Equal(["ada@acme.test"], run.Lines);
        Assert.All(run.Checkpoints, checkpoint => Assert.DoesNotContain(canary, checkpoint, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Memory, "none")]
    [InlineData(RememberingStorageDriver.Key, "canary-7141")]
    public async Task A_result_of_a_loop_pass_follows_the_same_rule(string storage, string afterTheWait)
    {
        const string canary = "canary-7141";
        var run = await BurstRun.StartAsync(Modes.Balanced, new() { Drivers = [new RememberingStorageDriver()], ActivitiesPerTurn = 1 },
            Sequence("root", Node("each", Types.ForEach, [Literal("Collection", new[] { 1 })], Structure("elsa.foreach.structure", new { body = "pass" }),
                [Slot("ForEach.Body", Sequence("pass",
                    Customer(new { contact = new { name = canary, email = "ada@acme.test" } }, [Capture("Name", "Name")]),
                    WriteLine("same-burst", Result("text", "customer", "Name")),
                    Wait(),
                    WriteLine("email", Result("text", "customer", "Email")),
                    WriteLine("name-after", VariableRead("text", "name"))))])),
            StoredVariable(storage, "name", "Name", "none", "String"));

        await run.ResumeWaitAsync(restarts: true);

        Assert.Equal([canary, "ada@acme.test", afterTheWait], run.Lines);
        Assert.All(run.Checkpoints, checkpoint => Assert.DoesNotContain(canary, checkpoint, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Address")]
    [InlineData("Name")]
    public async Task A_captured_part_of_another_captured_part_stays_out_of_every_checkpoint(string part)
    {
        const string canary = "canary-7141";
        var run = await BurstRun.StartAsync(Modes.Balanced, new() { Drivers = [new RememberingStorageDriver()] }, Sequence("root",
                Customer(new { contact = new { name = canary, address = canary } }, [Capture("Contact", "Contact"), Capture(part, part)]),
                WriteLine("same-burst", Result("text", "customer", part)),
                Wait()),
            StoredVariable(Memory, "part", part, null, "String"), StoredVariable(RememberingStorageDriver.Key, "contact", "Contact"));

        Assert.Equal([canary], run.Lines);
        Assert.All(run.Checkpoints, checkpoint => Assert.DoesNotContain(canary, checkpoint, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_strict_step_that_waits_leaves_no_copy_of_the_value_it_read()
    {
        // A strict step keeps what it read, to tell later whether another step replaced it (spec 1221 FR-012).
        const string canary = "canary-7141";
        var run = await BurstRun.StartAsync(Modes.Balanced, Sequence("root",
                Set("assign", "card", Literal("value", new { listensTo = "acme.paid", number = canary })),
                Node("wait", Types.Event, [VariableMember("EventName", "card", "listensTo")], captures: [Capture("Payload", "Card")], metadata: Strict)),
            StoredVariable(Memory, "card", "Card", new { listensTo = "acme.paid" }));

        Assert.All(run.Checkpoints, checkpoint => Assert.DoesNotContain(canary, checkpoint, StringComparison.Ordinal));
        Assert.Equal(Contract.ActorStatus.Finished, (await run.ResumeWaitAsync(payload: "paid")).Status);
    }

    [Fact]
    public async Task A_strict_step_that_waits_leaves_no_copy_of_the_inputs_beside_the_one_it_read()
    {
        const string canary = "canary-7141";
        var run = await BurstRun.StartAsync(Modes.Balanced, new()
            {
                Input = new JsonObject { ["Event"] = "acme.paid", ["Card"] = canary },
                Inputs = [new("Event", new("String"), isRequired: true), new("Card", new("String"), isRequired: false) { StorageDriverKey = Memory }]
            },
            Sequence("root", Node("wait", Types.Event, [Request("EventName", "Event")], metadata: Strict)));

        Assert.All(run.Checkpoints, checkpoint => Assert.DoesNotContain(canary, checkpoint, StringComparison.Ordinal));
        Assert.Equal(Contract.ActorStatus.Finished, (await run.ResumeWaitAsync()).Status);
    }

    [Theory]
    [InlineData(Modes.Balanced)]
    [InlineData(Modes.Durable)]
    public async Task A_container_variable_follows_the_same_rule(string mode)
    {
        var structure = Structure("elsa.sequence.structure", new { activities = new[] { "assign", "before", "wait", "after" } }) with
        {
            ScopeDeclarations = [StoredVariable(Memory, "local", "Local", 0, "Int32")]
        };
        var run = await BurstRun.StartAsync(mode, Node("scope", Types.Sequence, structure: structure, slots: [Slot("Sequence.Activities",
            Intrinsic("assign", WorkflowIntrinsicKind.Set, new RuntimeVariableReference("local", "scope"), Literal(WorkflowIntrinsicInputKeys.Value, 15, "Int32")),
            SetOutput("before", "before", VariableRead("value", "local", "scope")),
            Wait(),
            SetOutput("after", "after", VariableRead("value", "local", "scope")))]));

        var finished = await run.ResumeWaitAsync();

        Assert.Equal(15, finished.Output!["before"]!.GetValue<int>());
        Assert.Equal(0, finished.Output["after"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(Modes.Balanced)]
    [InlineData(Modes.Durable)]
    public async Task A_reusable_activitys_input_and_variable_start_the_next_burst_from_their_own_defaults(string mode)
    {
        // The input is bound to 715 and its default is 5. The variable's initial value is the input, and the body assigns
        // the variable to the output after the wait.
        var run = await BurstRun.StartAsync(mode, Sequence("root",
                MappingStructureTests.Graph("approve", out _, inner: Wait(), inputDriver: Memory, variableDriver: Memory, amount: Literal("amount", 715, "Int32")),
                SetOutput("after", "after", VariableRead("value", "v-out"))),
            Variable("v-out", "out"));

        Assert.DoesNotContain("715", run.Checkpoints[^1], StringComparison.Ordinal);
        Assert.Equal(5, (await run.ResumeWaitAsync()).Output!["after"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_reusable_activitys_output_lasts_for_its_burst_only()
    {
        var run = await BurstRun.StartAsync(Modes.Durable, Sequence("root",
                MappingStructureTests.Graph("approve", out _, outputDriver: Memory, amount: Literal("amount", 715, "Int32")),
                SetOutput("before", "before", Result("value", "approve", "result")),
                Wait(),
                SetOutput("after", "after", Result("value", "approve", "result"))),
            StoredVariable(Memory, "v-out", "out"));

        var finished = await run.ResumeWaitAsync();

        Assert.Equal(715, finished.Output!["before"]!.GetValue<int>());
        Assert.Null(finished.Output["after"]);
    }

    [Fact]
    public async Task An_output_whose_key_has_a_dot_stays_out_of_every_checkpoint()
    {
        const string canary = "canary-7141";
        var run = await BurstRun.StartAsync(Modes.Balanced, Sequence("root",
            Reusable([], Sequence("body"), outputs:
            [
                new { referenceKey = "card.number", type = new { alias = "String" }, storageDriverKey = Memory }
            ], outputMappings: [new { outputReferenceKey = "card.number", source = new { syntax = "Literal", value = canary } }]),
            Wait()));

        Assert.All(run.Checkpoints, checkpoint => Assert.DoesNotContain(canary, checkpoint, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_supplied_input_starts_the_next_burst_from_a_default_that_is_an_expression()
    {
        await using var scripts = Scripts();
        var run = await BurstRun.StartAsync(Modes.Balanced, new() { Expressions = Expressions(scripts) },
            Reusable([Input("card", "'the ' + 'default'")], Sequence("body",
                WriteLine("before", Request("text", "card")), Wait(), WriteLine("after", Request("text", "card"))), Literal("card", "supplied", "String")));

        await run.ResumeWaitAsync();

        Assert.Equal(["supplied", "the default"], run.Lines);
    }

    [Theory]
    [InlineData(Modes.Balanced)]
    [InlineData(Modes.Durable)]
    public async Task A_default_that_fails_in_the_next_burst_faults_the_reusable_activity(string mode)
    {
        // The second default reads the first input, which was supplied for the first burst only.
        await using var scripts = Scripts();
        var run = await BurstRun.StartAsync(mode, new() { Expressions = Expressions(scripts) },
            Reusable([Input("card"), Input("upper", "args.card.toUpperCase()")], Sequence("body",
                WriteLine("before", Request("text", "upper")), Wait(), WriteLine("after", Literal("text", "after"))), Literal("card", "supplied", "String")));

        var ended = await run.ResumeWaitAsync();

        Assert.Equal(["SUPPLIED"], run.Lines);
        Assert.Equal(Contract.ActorStatus.Faulted, ended.Status);
        Assert.Contains("input default 'upper'", ended.Output!["Message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    /// <summary>A placed reusable activity with memory-only inputs.</summary>
    private static ExecutableNode Reusable(object[] inputs, ExecutableNode body, RuntimeInputBinding? supplied = null, object[]? outputs = null,
        object[]? outputMappings = null) =>
        Node("reusable", "Acme.Reusable", supplied is null ? [] : [supplied], slots: [Slot("activity-graph", body)], descriptorType: "elsa.graph-activity",
            descriptor: new { entryNodeId = "body", inputs, outputs, outputMappings });

    /// <summary>An installed activity that produces <paramref name="result"/> and declares outputs inside its contact.</summary>
    private static ExecutableNode Customer(object result, RuntimeOutputCapture[] captures)
    {
        var produce = Node("customer", Types.Inline, [Literal("Expression", result)]);
        var contract = produce.ActivityContract!;
        var text = new ValueTypeDescriptor("String");
        return new(produce.ExecutableNodeId, produce.AuthoredActivityId, produce.ActivityType, produce.ActivityTypeVersion,
            produce.DescriptorType, produce.DescriptorPayload, produce.InputBindings, produce.Metadata,
            activityContract: new(contract.ActivityTypeKey, contract.ContractVersion, contract.DescriptorKind, contract.DescriptorPayload, [],
                new(contract.Result.Type, isRequired: false, ActivityValuePolicy.Default,
                [
                    new("Contact", "contact", new("Object"), false, ActivityValuePolicy.Default),
                    new("Name", "contact.name", text, false, ActivityValuePolicy.Default),
                    new("Address", "contact.address", text, false, ActivityValuePolicy.Default),
                    new("Email", "contact.email", text, false, ActivityValuePolicy.Default)
                ]), contract.Outcomes, contract.Activation, contract.SideEffectProfile),
            outputCaptures: captures.ToDictionary(capture => capture.OutputName, StringComparer.Ordinal));
    }

    private static object Input(string key, string? script = null) => new
    {
        referenceKey = key, type = new { alias = "String" }, storageDriverKey = Memory,
        @default = script is null ? null : new { syntax = "JavaScript", value = script }
    };

    private static ServiceProvider Scripts()
    {
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        services.AddSingleton<IWellKnownTypeRegistry>(new InstalledActivityTests.Registry(("String", typeof(string))));
        return services.BuildServiceProvider();
    }

    private static PortableNativeExpressions Expressions(IServiceProvider services) =>
        new(() => (services, new MappedRunTests.NoLifetime()), new MappedRunTests.Warnings());

    private static readonly IReadOnlyDictionary<string, string> Strict =
        new Dictionary<string, string> { [RuntimeMetadataKeys.LostUpdateMode] = RuntimeMetadataKeys.LostUpdateModeFault };

    private static ExecutableNode Wait() => Node("wait", Types.Event, [Literal("EventName", "acme.paid", "String")]);
}
