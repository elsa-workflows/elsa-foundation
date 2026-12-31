using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #6321: Elsa 3 looked a variable's name up from the script's activity outwards, through every enclosing Sequence,
/// Flowchart and Parallel, and then in the workflow. A script's read binds to the declaration Elsa 3 found.
/// </summary>
public sealed class Elsa3ContainerVariableReadTests
{
    [Theory]
    [InlineData("getOrder()")]
    [InlineData("getVariable('Order')")]
    [InlineData("variables.Order")]
    public async Task A_read_reaches_the_enclosing_containers_variable(string read)
    {
        var result = await ConvertAsync(Declaring("scope", [("local", "Order")], Read(read)));

        AssertReads(result, "scope", "local", "variables.Order");
    }

    [Theory]
    [InlineData("getOrder()")]
    [InlineData("getVariable('Order')")]
    public async Task The_nearest_declaration_wins(string read)
    {
        var inner = Declaring("inner", [("inner-order", "Order")], Read(read));

        var result = await ConvertAsync(Declaring("outer", [("outer-order", "Order")], inner), workflowVariables: [Variable("workflow-order", "Order")]);

        AssertReads(result, "inner", "inner-order", "variables.Order");
    }

    [Fact]
    public async Task A_read_outside_the_container_reaches_the_workflows_variable()
    {
        var root = Sequence("root", Declaring("scope", [("local", "Order")]), Read("getOrder()"));

        var result = await ConvertAsync(root, workflowVariables: [Variable("workflow-order", "Order")]);

        AssertReads(result, VariableReference.WorkflowScopeId, "workflow-order", "variables.Order");
    }

    [Fact]
    public async Task An_accessor_two_names_share_reads_the_outermost_name_as_Elsa_3_registered_it_last()
    {
        var root = Declaring("outer", [("outer-order", "Order")], Declaring("inner", [("inner-order", "order")], Read("getOrder()")));

        AssertReads(await ConvertAsync(root), "outer", "outer-order", "variables.Order");
    }

    [Fact]
    public async Task A_setter_writes_the_enclosing_containers_variable()
    {
        var script = Activity("node", "Elsa.RunJavaScript", ("script", Literal("setOrder('acme');")));

        var result = await ConvertAsync(Declaring("scope", [("local", "Order")], script));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains("variables.Order = ", JsonSerializer.Serialize(Node(result.Value!.State, "node")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_variables_of_one_name_in_the_container_are_ambiguous()
    {
        var result = await ConvertAsync(Declaring("scope", [("one", "Order"), ("two", "Order")], Read("getOrder()")));

        AssertRefused(result, Elsa3ImportDiagnosticCodes.AmbiguousReference);
    }

    [Fact]
    public async Task A_loop_value_of_the_same_name_between_the_read_and_the_container_is_refused()
    {
        var loop = Activity("loop", "Elsa.ForEach", ("items", Literal("[\"acme\"]", "Object")));
        loop.AdditionalProperties["body"] = Port(Read("getCurrentItem()"));

        var result = await ConvertAsync(Declaring("scope", [("local", "currentItem")], loop));

        AssertRefused(result, Elsa3ImportDiagnosticCodes.ResolutionDiffers);
    }

    [Theory]
    [InlineData("getOrder()", Elsa3ImportDiagnosticCodes.HostFunctionMissing)]
    [InlineData("getVariable('Order')", Elsa3ImportDiagnosticCodes.DanglingReference)]
    public async Task A_reusable_reading_its_callers_variable_is_told_to_take_it_as_an_input(string read, string code)
    {
        var result = await ConvertAsync(Sequence("root", Read(read)), isReusable: true);

        var diagnostic = AssertRefused(result, code);
        Assert.Contains("the workflow that uses it", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("add an input 'Order'", diagnostic.Guidance, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("setOrder('acme');", Elsa3ImportDiagnosticCodes.HostFunctionMissing)]
    [InlineData("setVariable('Order', 'acme');", Elsa3ImportDiagnosticCodes.SetterOfUndeclaredVariable)]
    public async Task A_reusable_writing_its_callers_variable_is_told_to_give_it_as_an_output(string script, string code)
    {
        var result = await ConvertAsync(Sequence("root", Activity("node", "Elsa.RunJavaScript", ("script", Literal(script)))), isReusable: true);

        var diagnostic = AssertRefused(result, code);
        Assert.Contains("the workflow that uses it", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("add an output 'Order'", diagnostic.Guidance, StringComparison.Ordinal);
    }

    private static Elsa3Activity Read(string read) => Activity("node", "Elsa.WriteLine", ("text", Expression("JavaScript", read)));

    private static Elsa3Variable Variable(string id, string name) => new() { Id = id, Name = name, TypeName = "String" };

    private static Elsa3Activity Declaring(string id, (string Id, string Name)[] variables, params Elsa3Activity[] children)
    {
        var container = Sequence(id, children);
        container.AdditionalProperties["variables"] = JsonSerializer.SerializeToElement(variables.Select(item => new { id = item.Id, name = item.Name, typeName = "String" }));
        return container;
    }

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(
        Elsa3Activity root, Elsa3Variable[]? workflowVariables = null, bool isReusable = false) =>
        ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(root, variables: workflowVariables ?? []), isReusable: isReusable);

    private static Elsa3MigrationDiagnostic AssertRefused(Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> result, string code)
    {
        Assert.False(result.Succeeded);
        return Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == code);
    }

    private static void AssertReads(Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> result, string scopeNodeId, string variableKey, string source)
    {
        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var expression = ReadExpression(result);
        Assert.Equal(source, expression.Source);
        var parameter = Assert.IsType<VariableExpressionParameterBinding>(Assert.Single(expression.Parameters).Value);
        Assert.Equal((scopeNodeId, variableKey), (parameter.DeclaringScopeNodeId, parameter.VariableKey));
    }

    private static ExpressionDefinition ReadExpression(Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> result)
    {
        var argument = Input(Node(result.Value!.State, "node"), "text");
        return (argument.Value.Value is JsonElement element ? element : JsonSerializer.SerializeToElement(argument.Value.Value))
            .Deserialize<ExpressionDefinition>(Elsa.Serialization.Core.JsonBaseline.Options)!;
    }
}
