using System.Text.Json.Nodes;
using Elsa.Expressions;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// #6797: a workflow variable may be named <c>input</c>, <c>output</c>, <c>currentItem</c>, <c>currentIndex</c> or
/// <c>index</c>. The kernel keeps the run's input, the workflow's outputs and its loops' iteration values under those
/// names, so the mapper keeps such a variable under another one, and every read, Set, capture and script read of it
/// reaches the variable the designer bound.
/// </summary>
public sealed class KernelNamedVariableTests
{
    [Theory]
    [InlineData("input")]
    [InlineData("output")]
    [InlineData("currentItem")]
    [InlineData("currentIndex")]
    [InlineData("index")]
    [InlineData("@input")]
    public async Task A_workflow_variable_with_a_name_this_host_uses_is_read_and_set_as_any_other(string name)
    {
        var root = Sequence("root",
            SetOutput("first", "first", VariableRead("value", "v-1")),
            Set("set", "v-1", Request("value", "given")),
            SetOutput("second", "second", VariableRead("value", "v-1")),
            // The run's input and the workflow's outputs are still what they were.
            SetOutput("echo", "given", Request("value", "given")));
        var workflow = NativeExecutableMapper.Map(Executable(root, Variable("v-1", name, "initial", "String"), Variable("v-2", "other", "untouched", "String")));

        var turn = await NativeTurn.StartAsync(workflow, input: new JsonObject { ["given"] = "set" });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("{\"first\":\"initial\",\"second\":\"set\",\"given\":\"set\"}", Native.Conversions.Text(turn.Output));
        Assert.Equal(new Native.VariableBinding("@" + name), workflow.Nodes["first"].Inputs["Value"]);
        Assert.Equal("set", turn.Native.Variables["@" + name]!.GetValue<string>());
        Assert.Equal("untouched", turn.Native.Variables["other"]!.GetValue<string>());
    }

    [Fact]
    public void Two_variables_never_share_a_name_on_this_host()
    {
        var workflow = NativeExecutableMapper.Map(Executable(Sequence("root",
                WriteLine("a", VariableRead("text", "v-1")), WriteLine("b", VariableRead("text", "v-2")), WriteLine("c", VariableRead("text", "v-3"))),
            Variable("v-1", "input"), Variable("v-2", "@input"), Variable("v-3", "@@input")));

        Assert.Equal(["@input", "@@input", "@@@input"], new[] { "a", "b", "c" }.Select(node => ((Native.VariableBinding)workflow.Nodes[node].Inputs["Text"]).Name));
    }

    [Fact]
    public async Task A_variable_named_index_and_the_index_of_a_For_are_read_apart()
    {
        // The issue's case. Publication binds each read by key and declaring scope: the loop's index to the loop, the
        // workflow's variable to the workflow. Native reads a name innermost first, and the two no longer share one.
        var root = Sequence("root",
            Node("count", Types.For, [Literal("Start", 0, "Int32"), Literal("End", 3, "Int32")], Structure("elsa.for.structure", new { body = "pass" }),
                [Slot("For.Body", Sequence("pass",
                    SetOutput("mine", "mine", VariableRead("value", "v-index")),
                    SetOutput("loops", "loops", VariableRead("value", "index", scope: "count")),
                    Set("keep", "v-output", VariableRead("value", "index", scope: "count"))))]),
            SetOutput("after", "after", VariableRead("value", "v-index")),
            SetOutput("kept", "kept", VariableRead("value", "v-output")));
        var workflow = NativeExecutableMapper.Map(Executable(root, Variable("v-index", "index", "mine", "String"), Variable("v-output", "output")));

        var turn = await NativeTurn.StartAsync(workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("{\"mine\":\"mine\",\"loops\":2,\"after\":\"mine\",\"kept\":2}", Native.Conversions.Text(turn.Output));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Variables_named_as_a_ForEachs_own_and_the_loops_own_are_read_apart(bool exposeIndex)
    {
        var root = Sequence("root",
            Node("each", Types.ForEach, [Literal("Collection", new[] { "a", "b" }), Literal("ExposeIndex", exposeIndex, "Boolean")], Structure("elsa.foreach.structure", new { body = "pass" }),
                [Slot("ForEach.Body", Sequence("pass",
                    SetOutput("my-item", "myItem", VariableRead("value", "v-item")),
                    SetOutput("my-index", "myIndex", VariableRead("value", "v-position")),
                    SetOutput("loop-item", "loopItem", VariableRead("value", "currentItem", scope: "each"))))]));
        var workflow = NativeExecutableMapper.Map(Executable(root, Variable("v-item", "currentItem", "mine", "String"), Variable("v-position", "currentIndex", 42, "Int32")));

        var turn = await NativeTurn.StartAsync(workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("{\"myItem\":\"mine\",\"myIndex\":42,\"loopItem\":\"b\"}", Native.Conversions.Text(turn.Output));
    }

    [Fact]
    public async Task A_captured_result_is_written_to_the_variable_named_output_and_not_to_the_workflows_outputs()
    {
        var root = Sequence("root", MappingStructureTests.Graph("approve", out _, capture: "output"), SetOutput("write", "captured", VariableRead("value", "v-out")));
        var workflow = NativeExecutableMapper.Map(Executable(root, Variable("v-out", "output")));

        var turn = await NativeTurn.StartAsync(workflow, MappedRunTests.GraphOutputOptions());

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(["@output"], workflow.Nodes["approve"].Captures.Keys);
        Assert.Equal("{\"captured\":7}", Native.Conversions.Text(turn.Output));
    }

    [Fact]
    public async Task A_script_reads_each_name_from_the_variable_publication_resolved_it_to()
    {
        // Spec 1222: a script reads a variable by name, and publication lists the variable each name resolves to at the
        // node, nearest scope first. Inside the For the name 'index' is the loop's; outside it, the workflow's variable.
        var outside = new VariableReadFallback([new("index", WorkflowScope, "v-index"), new("output", WorkflowScope, "v-output"), new("input", WorkflowScope, "v-input")]);
        var inside = new VariableReadFallback([new("index", "count", "index"), new("output", WorkflowScope, "v-output")]);
        const string script = "variables.index + '|' + variables.output + '|' + variables['in' + 'put']";
        var root = Sequence("root",
            Node("count", Types.For, [Literal("Start", 0, "Int32"), Literal("End", 2, "Int32")], Structure("elsa.for.structure", new { body = "pass" }),
                [Slot("For.Body", SetOutput("pass", "inside", Expression("value", "JavaScript", "variables.index + '|' + variables.output", "String", fallback: inside)))]),
            SetOutput("out", "outside", Expression("value", "JavaScript", script, "String", fallback: outside)));
        var workflow = NativeExecutableMapper.Map(Executable(root,
            Variable("v-index", "index", "mine", "String"), Variable("v-output", "output", "kept", "String"), Variable("v-input", "input", "own", "String")));
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        var warnings = new MappedRunTests.Warnings();

        var turn = await NativeTurn.StartAsync(workflow, new() { Expressions = new PortableNativeExpressions(() => (provider, new MappedRunTests.NoLifetime()), warnings) },
            input: new JsonObject { ["given"] = "run input" });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("{\"inside\":\"1|kept\",\"outside\":\"mine|kept|own\"}", Native.Conversions.Text(turn.Output));
        Assert.Empty(warnings.Reported);
        Assert.Equal([new Native.HostVariableRead("index", "@index"), new("output", "@output"), new("input", "@input")],
            Assert.IsType<Native.HostExpressionBinding>(workflow.Nodes["out"].Inputs["Value"]).VariableReads);
    }

    [Fact]
    public void A_marker_without_candidates_reads_a_workflow_variable_named_as_a_hidden_loop_index()
    {
        // A ForEach whose ExposeIndex is false declares no currentIndex at publication, so the name is the workflow's
        // variable there. Native's loop always has an index, under a name the variable no longer shares.
        var line = WriteLine("line", Expression("text", "JavaScript", "variables.currentIndex", "String", fallback: new VariableReadFallback([])));
        var root = Node("each", Types.ForEach, [Literal("Collection", new[] { 1, 2 }), Literal("ExposeIndex", false, "Boolean")],
            Structure("elsa.foreach.structure", new { body = "line" }), [Slot("ForEach.Body", line)]);

        var workflow = NativeExecutableMapper.Map(Executable(root, Variable("v-position", "currentIndex")));

        Assert.Equal([new Native.HostVariableRead("currentItem", "currentItem"), new("currentIndex", "@currentIndex")],
            Assert.IsType<Native.HostExpressionBinding>(workflow.Nodes["line"].Inputs["Text"]).VariableReads);
    }
}
