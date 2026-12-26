using Elsa.Workflows.Engine.Serving;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Model;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// #7141, #5698: a variable, input or output whose definition names a host's own storage driver is kept by that driver.
/// The run's state holds only the driver's key and what the driver returned; every read gets the decoded value.
/// </summary>
public sealed class HostStorageDriverTests
{
    private const string Canary = "canary-7141";
    private readonly RememberingStorageDriver _driver = new();

    private BurstRun.Options Host => new() { Drivers = [_driver] };

    [Theory]
    [InlineData(Modes.Balanced, false)]
    [InlineData(Modes.Balanced, true)]
    [InlineData(Modes.Durable, false)]
    [InlineData(Modes.Durable, true)]
    public async Task A_variable_survives_a_wait_and_the_state_never_holds_its_value(string mode, bool restarts)
    {
        var run = await BurstRun.StartAsync(mode, Host, Sequence("root",
                Set("assign", "card", Literal("value", new { number = Canary })),
                Wait(),
                WriteLine("whole", VariableMember("text", "card", "number"))),
            StoredVariable(RememberingStorageDriver.Key, "card", "Card"));

        await run.ResumeWaitAsync(restarts);

        Assert.Equal([Canary], run.Lines);
        Assert.All(run.Checkpoints, checkpoint => Assert.DoesNotContain(Canary, checkpoint, StringComparison.Ordinal));
        Assert.Contains("""{"Driver":"Acme.BlobStorageDriver","Encoding":{"blob":"blob-1"}}""", run.Checkpoints[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_value_is_stored_again_only_after_it_changed()
    {
        await BurstRun.StartAsync(Modes.Durable, Host, Sequence("root",
                Set("first", "total", Literal("value", 15, "Int32")),
                WriteLine("between", Literal("text", "between")),
                Set("same", "total", Literal("value", 15, "Int32")),
                Set("second", "total", Literal("value", 20, "Int32"))),
            StoredVariable(RememberingStorageDriver.Key, "total", "Total", 0, "Int32"));

        Assert.Equal([("w:/Total", "0"), ("w:/Total", "15"), ("w:/Total", "20")], _driver.Stored);
    }

    [Fact]
    public async Task A_container_variable_is_kept_by_its_driver()
    {
        var structure = Structure("elsa.sequence.structure", new { activities = new[] { "assign", "wait", "after" } }) with
        {
            ScopeDeclarations = [StoredVariable(RememberingStorageDriver.Key, "local", "Local", "none", "String")]
        };
        var run = await BurstRun.StartAsync(Modes.Balanced, Host, Node("scope", Types.Sequence, structure: structure, slots: [Slot("Sequence.Activities",
            Intrinsic("assign", WorkflowIntrinsicKind.Set, new RuntimeVariableReference("local", "scope"), Literal(WorkflowIntrinsicInputKeys.Value, Canary, "String")),
            Wait(),
            WriteLine("after", VariableRead("text", "local", "scope")))]));

        Assert.DoesNotContain(Canary, run.Checkpoints[^1], StringComparison.Ordinal);
        await run.ResumeWaitAsync(restarts: true);

        Assert.Equal([Canary], run.Lines);
    }

    [Theory]
    [InlineData(Modes.Balanced)]
    [InlineData(Modes.Durable)]
    public async Task An_input_and_an_output_are_kept_by_their_drivers_and_a_parent_gets_the_value(string mode)
    {
        var run = await BurstRun.StartAsync(mode, Host with
            {
                Input = new JsonObject { ["Card"] = Canary },
                Inputs = [new("Card", new("String"), isRequired: true) { StorageDriverKey = RememberingStorageDriver.Key }],
                OutputDrivers = new() { ["Receipt"] = RememberingStorageDriver.Key }
            },
            Sequence("root", Wait(), SetOutput("receipt", "Receipt", Request("value", "Card")), SetOutput("plain", "Plain", Literal("value", 1, "Int32"))));

        var finished = await run.ResumeWaitAsync(restarts: true);

        Assert.All(run.Checkpoints, checkpoint => Assert.DoesNotContain(Canary, checkpoint, StringComparison.Ordinal));
        Assert.Contains(_driver.Stored, value => value.Location == "i:/Card");
        Assert.Contains(_driver.Stored, value => value.Location == "o:/Receipt");
        Assert.Equal(Canary, finished.Output!["Receipt"]!.GetValue<string>());
        // The terminal record holds the outputs the state may hold.
        Assert.Equal("""{"Plain":1}""", finished.RecordedOutput!.ToJsonString());
    }

    [Fact]
    public async Task A_memory_only_input_lasts_for_the_first_burst_and_a_memory_only_output_reaches_the_parent_only()
    {
        const string memory = WellKnownRuntimeDurableValueStorageDrivers.Memory;
        var run = await BurstRun.StartAsync(Modes.Balanced, new()
            {
                Input = new JsonObject { ["Card"] = Canary },
                Inputs = [new("Card", new("String"), isRequired: false, defaultValue: System.Text.Json.JsonSerializer.SerializeToElement("none")) { StorageDriverKey = memory }],
                OutputDrivers = new() { ["Receipt"] = memory }
            },
            Sequence("root", WriteLine("before", Request("text", "Card")), Wait(), WriteLine("after", Request("text", "Card")),
                SetOutput("receipt", "Receipt", Literal("value", Canary, "String"))));

        var finished = await run.ResumeWaitAsync();

        Assert.Equal([Canary, "none"], run.Lines);
        Assert.All(run.Checkpoints, checkpoint => Assert.DoesNotContain(Canary, checkpoint, StringComparison.Ordinal));
        Assert.Equal(Canary, finished.Output!["Receipt"]!.GetValue<string>());
        Assert.Equal("{}", finished.RecordedOutput!.ToJsonString());
    }

    [Fact]
    public async Task A_published_activitys_Test_Run_records_its_outputs_without_the_one_that_a_driver_keeps()
    {
        var run = await BurstRun.StartAsync(Modes.Ephemeral, Host with { TestsPublishedActivity = true },
            MappingStructureTests.Graph("approve", out _, outputDriver: RememberingStorageDriver.Key, amount: Literal("amount", 715, "Int32")),
            Variable("v-out", "out"));

        Assert.Equal("""{"echo":715,"result":715}""", Sorted(run.Turn.Output!["outputs"]!));
        Assert.Equal("""{"echo":715}""", Sorted(run.Turn.RecordedOutput!["outputs"]!));
        Assert.Contains("r:approve/result", _driver.Stored.Select(value => value.Location));

        static string Sorted(JsonNode outputs) =>
            new JsonObject(outputs.AsObject().OrderBy(output => output.Key).Select(output => KeyValuePair.Create(output.Key, output.Value?.DeepClone()))).ToJsonString();
    }

    [Fact]
    public async Task A_driver_that_fails_to_store_leaves_no_expression_session_open()
    {
        var expressions = new OpenSessions();
        _driver.Fails = true;

        await Assert.ThrowsAsync<IOException>(() => BurstRun.StartAsync(Modes.Balanced, Host with { Expressions = expressions },
            Sequence("root", Set("assign", "card", Expression("value", "JavaScript", "'x'", "String"))),
            StoredVariable(RememberingStorageDriver.Key, "card", "Card", Canary, "String")));

        Assert.Equal((1, 0), (expressions.Opened, expressions.Open));
    }

    [Fact]
    public async Task A_driver_that_fails_fails_the_turn_so_that_the_engine_runs_it_again()
    {
        var run = await BurstRun.StartAsync(Modes.Balanced, Host, Sequence("root", Wait(), WriteLine("after", VariableRead("text", "card"))),
            StoredVariable(RememberingStorageDriver.Key, "card", "Card", Canary, "String"));

        _driver.Fails = true;
        await Assert.ThrowsAsync<IOException>(() => run.ResumeWaitAsync());
        _driver.Fails = false;
        await run.ResumeWaitAsync();

        Assert.Equal([Canary], run.Lines);
    }

    [Fact]
    public void A_host_without_the_driver_refuses_the_workflow_and_names_the_key()
    {
        var refused = Assert.Throws<NativeMappingRefusedException>(() => BurstRun.Map(new(),
            BurstRun.Compile(new(), WriteLine("root", Literal("text", "hi", "String")), StoredVariable(RememberingStorageDriver.Key, "card", "Card"))));

        Assert.Contains("'Acme.BlobStorageDriver'", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_result_that_a_variable_takes_whole_is_kept_by_that_variables_driver()
    {
        // The activity's own output names another driver, which may not store the type of the whole result.
        var other = new RememberingStorageDriver("Acme.OtherDriver");
        var placed = MappingStructureTests.Graph("approve", out _, outputDriver: other.DriverKey);
        var root = Node("approve", placed.ActivityType, [.. placed.InputBindings.Values], slots: [.. placed.ChildSlots],
            captures: [Capture("$result", "Card")], descriptorType: "elsa.graph-activity", descriptor: placed.DescriptorPayload);
        var options = Host with { Drivers = [_driver, other] };

        var workflow = BurstRun.Map(options, BurstRun.Compile(options, root, StoredVariable(RememberingStorageDriver.Key, "card", "Card")));

        Assert.Equal(NativeValueStorage.In(RememberingStorageDriver.Key), workflow.Nodes["approve"].ResultStorage[""]);
    }

    private static ExecutableNode Wait() => Node("wait", Types.Event, [Literal("EventName", "acme.paid", "String")]);

    private sealed class OpenSessions : INativeExpressions, INativeExpressionSession
    {
        public int Opened { get; private set; }
        public int Open { get; private set; }

        INativeExpressionSession INativeExpressions.Open(CancellationToken cancellationToken)
        {
            Opened++;
            Open++;
            return this;
        }

        public JsonNode? Evaluate(HostExpression expression, IReadOnlyDictionary<string, JsonNode?> parameters, IReadOnlyDictionary<string, JsonNode?> variables) =>
            expression.Text;

        public ValueTask DisposeAsync()
        {
            Open--;
            return ValueTask.CompletedTask;
        }
    }
}
