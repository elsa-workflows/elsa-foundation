using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Conversion;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>A loop that stores its current value in a variable writes it at the start of each pass, as Elsa 3 did (#6932).</summary>
public sealed class Elsa3LoopCaptureTests
{
    [Theory]
    [InlineData("Elsa.For", "Int32", "index")]
    [InlineData("Elsa.For", "Object", "index")]
    [InlineData("Elsa.ForEach", "Object", "currentItem")]
    public async Task Each_pass_writes_the_variable_before_the_body_runs(string loopType, string variableType, string loopVariable)
    {
        var state = await ConvertAsync(variableType, Loop(loopType, Read("read")));

        var pass = Node(state, "loop.pass");
        Assert.Equal(["loop.set-value", "read"], Children(pass));
        var write = Node(state, "loop.set-value");
        Assert.Equal((AuthoredWorkflowIntrinsicKind.Set, "current"), (write.Intrinsic!.Kind, write.Intrinsic.Variable!.ReferenceKey));
        Assert.True(write.Intrinsic.Variable.IsWorkflowScope);
        var value = Assert.Single(write.Inputs).Value;
        Assert.Equal("Variable", value.ExpressionType);
        var source = Assert.IsType<JsonElement>(value.Value);
        Assert.Equal(("loop", loopVariable), (source.GetProperty("declaringScopeId").GetString(), source.GetProperty("referenceKey").GetString()));
        AssertReadsVariable(state, "read");
    }

    [Fact]
    public async Task A_step_after_the_loop_reads_the_last_value() =>
        AssertReadsVariable(await ConvertAsync("Int32", Loop("Elsa.For", Read("inside")), Read("after")), "after");

    [Fact]
    public async Task A_body_that_is_a_sequence_gets_the_step_first()
    {
        var state = await ConvertAsync("Int32", Loop("Elsa.For", Sequence("steps", Read("first"), Read("second"))));

        Assert.Equal(["loop.set-value", "first", "second"], Children(Node(state, "steps")));
    }

    [Fact]
    public async Task A_loop_without_a_body_still_writes_the_variable()
    {
        var state = await ConvertAsync("Int32", Loop("Elsa.For", null), Read("after"));

        Assert.Equal(["loop.set-value"], Children(Node(state, "loop.pass")));
    }

    [Theory]
    [InlineData("Elsa.For", "String", "index")]
    [InlineData("Elsa.ForEach", "Int32", "currentItem")]
    public async Task A_value_of_another_type_is_converted_as_Elsa3_did(string loopType, string variableType, string loopVariable)
    {
        var state = await ConvertAsync(variableType, Loop(loopType, Read("read")));

        var value = Assert.Single(Node(state, "loop.set-value").Inputs).Value;
        Assert.Equal("JavaScript", value.ExpressionType);
        var script = Assert.IsType<JsonElement>(value.Value).Deserialize<ExpressionDefinition>(Elsa.Serialization.Core.JsonBaseline.Options)!;
        Assert.Contains($"cannot be converted to {variableType}", script.Source, StringComparison.Ordinal);
        Assert.Contains($"variables.{loopVariable}", script.Source, StringComparison.Ordinal);
        var parameter = Assert.IsType<VariableExpressionParameterBinding>(Assert.Single(script.Parameters).Value);
        Assert.Equal(("loop", loopVariable), (parameter.DeclaringScopeNodeId, parameter.VariableKey));
    }

    [Fact]
    public async Task A_variable_of_a_container_around_the_loop_is_written_there()
    {
        var root = Sequence("root", Loop("Elsa.For", Read("read")));
        root.AdditionalProperties["variables"] = JsonSerializer.SerializeToElement(new[] { new { id = "current", name = "Current", typeName = "Int32" } });

        var state = await ConvertAsync(root);

        Assert.Equal(("current", "root"), (Node(state, "loop.set-value").Intrinsic!.Variable!.ReferenceKey, Node(state, "loop.set-value").Intrinsic!.Variable!.DeclaringScopeId));
    }

    [Fact]
    public async Task A_memory_slot_that_is_no_variable_gets_no_step()
    {
        var state = await ConvertAsync(Sequence("root", Loop("Elsa.For", Activity("node", "Elsa.WriteLine", ("text", Literal("acme"))))));

        Assert.Equal(["node"], Children(Node(state, "loop")));
    }

    private static void AssertReadsVariable(WorkflowDefinitionState state, string node)
    {
        var script = Assert.IsType<JsonElement>(Input(Node(state, node), "text").Value.Value).Deserialize<ExpressionDefinition>(Elsa.Serialization.Core.JsonBaseline.Options)!;
        var parameter = Assert.IsType<VariableExpressionParameterBinding>(Assert.Single(script.Parameters).Value);
        Assert.Equal(("workflow", "current"), (parameter.DeclaringScopeNodeId, parameter.VariableKey));
    }

    private static IEnumerable<string> Children(ActivityNode node) => Elsa3ImportedActivityNodes.Walk(node).Skip(1).Select(child => child.NodeId);

    private static Elsa3Variable Variable(string type) => new() { Id = "current", Name = "Current", TypeName = type };

    private static Elsa3Activity Read(string id) => Activity(id, "Elsa.WriteLine", ("text", Expression("JavaScript", "getVariable('Current')")));

    private static Elsa3Activity Loop(string type, Elsa3Activity? body)
    {
        var loop = type == "Elsa.For"
            ? Activity("loop", type, ("start", Literal("1", "Int32")), ("end", Literal("3", "Int32")))
            : Activity("loop", type, ("items", Literal("[\"1\",\"2\"]", "Object")));
        loop.AdditionalProperties["currentValue"] = Captured("current");
        if (body is not null)
            loop.AdditionalProperties["body"] = Port(body);
        return loop;
    }

    private static Task<WorkflowDefinitionState> ConvertAsync(string variableType, params Elsa3Activity[] steps) =>
        ConvertAsync(Sequence("root", steps), Variable(variableType));

    private static async Task<WorkflowDefinitionState> ConvertAsync(Elsa3Activity root, params Elsa3Variable[] variables)
    {
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root, variables: variables));
        Assert.True(result.Succeeded, string.Join(Environment.NewLine, result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        return result.Value!.State;
    }
}
