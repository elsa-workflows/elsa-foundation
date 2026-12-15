using System.Text.Json.Nodes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// A picked member the value does not have fails the step that reads it, naming the member (#6949; spec 1215, binding
/// contract section 4). Only an input that is optional and accepts null reads it as null.
/// </summary>
public sealed class MissingMemberReadTests
{
    private const string Order = """{"customerId":"cust-7","note":null,"customer":{"name":"Ada"},"lines":[{"sku":"A1"}]}""";

    [Fact]
    public async Task A_member_the_value_has_is_read()
    {
        var turn = await ReadIntoOutput(RequestMember("value", "order", "customer", "name"));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("Ada", turn.Output!["picked"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("VF-SEL-001", "'customerid'", "customerid")]                  // names match exactly
    [InlineData("VF-SEL-001", "'city'", "customer", "city")]
    [InlineData("VF-SEL-001", "'address'", "address", "city")]                // the first name that is missing
    [InlineData("VF-SEL-003", "'customerId' is a string", "customerId", "x")]
    [InlineData("VF-SEL-003", "'lines' is a list", "lines", "sku")]
    public async Task A_member_the_value_does_not_have_fails_the_run_and_is_named(string code, string named, params string[] segments)
    {
        var turn = await ReadIntoOutput(RequestMember("value", "order", segments));

        AssertFailed(turn, code, "Node 'output'", "workflow input 'order'", $"'{string.Join('.', segments)}'", named);
    }

    [Fact]
    public async Task A_missing_member_of_a_variable_fails_the_run()
    {
        var workflow = MapPrototype(Executable(Sequence("root",
            Set("set", "v-order", Request("value", "order")),
            SetOutput("output", "picked", VariableMember("value", "v-order", "customerid"))), Variable("v-order", "current")));

        AssertFailed(await NativeTurn.StartAsync(workflow, input: Input()), "VF-SEL-001", "variable 'current'", "'customerid'");
    }

    [Fact]
    public async Task A_missing_member_of_a_result_fails_the_run()
    {
        var workflow = MapPrototype(Executable(Sequence("root", InstalledActivityTests.Installed("producer"),
            SetOutput("output", "picked", ResultMember("value", "producer", "Customer", "nam")))));

        var turn = await NativeTurn.StartAsync(workflow, Answering(new() { ["customer"] = new JsonObject { ["name"] = "Ada" } }, []));

        AssertFailed(turn, "VF-SEL-001", "result of 'producer'", "'nam'");
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public async Task Only_an_optional_input_that_accepts_null_reads_a_missing_member_as_null(bool required, bool nullable, bool accepted)
    {
        var received = new List<JsonObject>();
        var workflow = MapPrototype(Executable(Sequence("root", Reader(required, nullable, "customerid"))));

        var turn = await NativeTurn.StartAsync(workflow, Answering([], received), Input());

        if (!accepted)
        {
            AssertFailed(turn, "VF-SEL-001", "input 'customerId'", "'customerid'");
            Assert.Empty(received);     // the activity never ran
            return;
        }
        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Null(Assert.Single(received)["customerId"]);
    }

    [Theory]
    [InlineData("customerId", "x")]
    [InlineData("lines", "sku")]
    public async Task A_value_without_members_fails_even_an_optional_input_that_accepts_null(params string[] segments)
    {
        var received = new List<JsonObject>();
        var workflow = MapPrototype(Executable(Sequence("root", Reader(required: false, nullable: true, segments))));

        AssertFailed(await NativeTurn.StartAsync(workflow, Answering([], received), Input()), "VF-SEL-003");
        Assert.Empty(received);
    }

    [Theory]
    [InlineData("note")]
    [InlineData("note", "text")]        // a null before the last name stops the read there
    public async Task A_null_member_is_read_as_null(params string[] segments)
    {
        var turn = await ReadIntoOutput(RequestMember("value", "order", segments));

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Null(turn.Output?["picked"]);
    }

    [Fact]
    public async Task A_member_of_a_source_without_a_value_is_read_as_null()
    {
        // A producer that did not run, and a variable nothing set, keep the meaning a whole-value read gives them.
        var workflow = MapPrototype(Executable(Sequence("root",
            SetOutput("output", "picked", VariableMember("value", "v-order", "customerId"))), Variable("v-order", "current")));

        Assert.Equal(Contract.ActorStatus.Finished, (await NativeTurn.StartAsync(workflow)).Status);
    }

    private static JsonObject Input() => new() { ["order"] = JsonNode.Parse(Order) };

    private static Task<NativeTurn> ReadIntoOutput(RuntimeInputBinding binding) =>
        NativeTurn.StartAsync(MapPrototype(Executable(Sequence("root", SetOutput("output", "picked", binding)))), input: Input());

    private static void AssertFailed(NativeTurn turn, string code, params string[] named)
    {
        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(code, turn.SubStatus);
        var message = turn.Output!["Message"]!.GetValue<string>();
        Assert.All(named, part => Assert.Contains(part, message, StringComparison.Ordinal));
        Assert.DoesNotContain("cust-7", message, StringComparison.Ordinal);     // names only, never the value read
    }

    private static FixtureNativeOptions Answering(JsonObject result, List<JsonObject> received) => new()
    {
        RunRegisteredLeaf = (call, _) =>
        {
            received.Add(call.Inputs);
            return ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Complete, result, "Done"));
        }
    };

    /// <summary>An installed activity whose one input reads the order's member, under a contract with the given rules.</summary>
    private static ExecutableNode Reader(bool required, bool nullable, params string[] segments)
    {
        var installed = InstalledActivityTests.Installed("reader", RequestMember("customerId", "order", segments));
        var pinned = installed.ActivityContract!;
        var contract = new ActivityContract(pinned.ActivityTypeKey, pinned.ContractVersion, pinned.DescriptorKind, pinned.DescriptorPayload,
            [new ActivityInputContract("customerId", "CustomerId", new ValueTypeDescriptor("String"), required, nullable, hasDefault: false, null, ActivityValuePolicy.Default)],
            pinned.Result, pinned.Outcomes, pinned.Activation, pinned.SideEffectProfile);
        return new(installed.ExecutableNodeId, installed.AuthoredActivityId, installed.ActivityType, installed.ActivityTypeVersion, installed.Descriptor,
            installed.InputBindings, installed.OutputCaptures, installed.Metadata, installed.ExecutionPlacement, activityContract: contract);
    }
}
