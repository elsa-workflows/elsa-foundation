using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3MemoryReferenceImportFixture;

namespace Elsa3.Mapping.Tests;

public sealed class Elsa3MemoryReferenceImportTests
{
    /// <summary>The reference key the fixture catalog declares for the <c>Value</c> input; the import stores the binding under it.</summary>
    private const string ValueInputKey = "key:value";

    [Theory]
    [InlineData("literal")]
    [InlineData("request")]
    [InlineData("variable")]
    [InlineData("result")]
    [InlineData("loop")]
    [InlineData("javascript")]
    [InlineData("liquid")]
    public async Task Import_valid_value_flow_lowers_to_canonical_authored_roles(string kind)
    {
        var testCase = CreateCase(kind);
        var fixture = new Elsa3MemoryReferenceImportFixture(testCase.Shapes);

        var result = await fixture.ImportAsync(testCase.Definition, $"{kind}.json");

        Assert.True(result.Succeeded, FormatDiagnostics(result.Diagnostics));
        Assert.NotNull(result.Value);
        testCase.AssertCanonical(result.Value);

        var stateJson = SerializeState(result.Value);
        foreach (var legacyMemoryId in testCase.LegacyMemoryIds)
            Assert.DoesNotContain(legacyMemoryId, stateJson, StringComparison.Ordinal);
    }

    private static ValidImportCase CreateCase(string kind) => kind switch
    {
        "literal" => LiteralCase(),
        "request" => WorkflowRequestCase(),
        "variable" => VariableCase(),
        "result" => ActivityResultCase(),
        "loop" => LoopCase(),
        "javascript" => JavaScriptCase(),
        "liquid" => LiquidCase(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown import fixture."),
    };

    private static ValidImportCase LiteralCase()
    {
        const string memoryId = "legacy:literal-input";
        var definition = Workflow("literal", Activity(
            "literal-node",
            "Elsa.Consumer",
            new Dictionary<string, JsonElement>
            {
                ["Value"] = Argument("Literal", "hello", memoryId),
            }));

        return Case(definition, [Consumer()], [memoryId], version =>
        {
            var value = ReadValue(FindInput(version, "literal-node", ValueInputKey));
            Assert.Equal("Literal", value.ExpressionType);
            Assert.Equal("hello", value.Value.GetString());
        });
    }

    private static ValidImportCase WorkflowRequestCase()
    {
        const string memoryId = "legacy:request-input";
        var definition = Workflow(
            "request",
            Activity("request-node", "Elsa.Consumer", new Dictionary<string, JsonElement>
            {
                ["Value"] = Argument("JavaScript", "getInput(\"customerId\")", memoryId),
            }),
            inputs:
            [
                new Elsa3WorkflowArgumentDefinition { Name = "customerId", Type = "String" },
            ]);

        return Case(definition, [Consumer()], [memoryId], version =>
        {
            var expression = ReadPortableExpression(ReadValue(FindInput(version, "request-node", ValueInputKey)));
            Assert.Equal("JavaScript", expression.Language);
            Assert.Equal("args.customerId", expression.Source);
            var parameter = Assert.IsType<WorkflowRequestExpressionParameterBinding>(expression.Parameters["customerId"]);
            Assert.Equal("customerId", parameter.MemberKey);
        });
    }

    private static ValidImportCase VariableCase()
    {
        const string memoryId = "legacy:variable-input";
        var definition = Workflow(
            "variable",
            Activity("variable-node", "Elsa.Consumer", new Dictionary<string, JsonElement>
            {
                ["Value"] = Argument("JavaScript", "getVariable(\"total\")", memoryId),
            }),
            variables:
            [
                new Elsa3Variable { Id = "variable-total", Name = "total", TypeName = "String", Value = "0" },
            ]);

        return Case(definition, [Consumer()], [memoryId], version =>
        {
            var expression = ReadPortableExpression(ReadValue(FindInput(version, "variable-node", ValueInputKey)));
            Assert.Equal("variables.total", expression.Source);
            var parameter = Assert.IsType<VariableExpressionParameterBinding>(expression.Parameters["variables.total"]);
            Assert.Equal(ExpressionParameterSurfaces.Variables, parameter.Surface);
            Assert.Equal("workflow", parameter.DeclaringScopeNodeId);
            Assert.Equal("variable-total", parameter.VariableKey);
        });
    }

    private static ValidImportCase ActivityResultCase()
    {
        var producer = Activity("producer", "Elsa.Producer", new Dictionary<string, JsonElement>
        {
            ["ReceiptId"] = MemoryReference("receipt"),
        });
        var consumer = Activity("consumer", "Elsa.Consumer", new Dictionary<string, JsonElement>
        {
            ["Value"] = Elsa3BuiltInConversionTests.VariableRead("receipt", "String"),
        });
        var definition = Workflow(
            "result",
            Activity("root", "Elsa.Sequence", children: [producer, consumer]),
            variables: [new Elsa3Variable { Id = "receipt", Name = "receipt", TypeName = "String" }]);

        return Case(definition, [Producer(), Consumer()], [], version => AssertVariable(version, "consumer", "workflow", "receipt"));
    }

    private static ValidImportCase LoopCase()
    {
        var loopBody = Activity("loop-body", "Elsa.Consumer", new Dictionary<string, JsonElement>
        {
            ["Value"] = Elsa3BuiltInConversionTests.VariableRead("item", "Object"),
        });
        // Elsa 3 serializes a ForEach body in its `body` port; Elsa 4 reads the current item from the loop's scoped
        // `currentItem` variable, declared by the loop node.
        var loop = Activity("loop", "Elsa.ForEach", new Dictionary<string, JsonElement>
        {
            ["CurrentValue"] = MemoryReference("item"),
            ["Body"] = JsonSerializer.SerializeToElement(loopBody, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
        });
        var definition = Workflow("loop", loop, variables: [new Elsa3Variable { Id = "item", Name = "item", TypeName = "Object" }]);

        // A dynamic input: a loop item into a typed one is refused (#4898).
        return Case(definition, [ActivityShape.Create("Elsa.Consumer", inputs: ["Value"], inputType: "Object")], [],
            version => AssertVariable(version, "loop-body", "workflow", "item"));
    }

    private static void AssertVariable(Elsa.Workflows.Design.Core.Contracts.IWorkflowDefinitionVersion version, string nodeId, string scopeId, string variableKey)
    {
        var value = ReadValue(FindInput(version, nodeId, ValueInputKey));
        Assert.Equal("Variable", value.ExpressionType);
        Assert.Equal(scopeId, GetProperty(value.Value, "declaringScopeId").GetString());
        Assert.Equal(variableKey, GetProperty(value.Value, "referenceKey").GetString());
    }

    private static ValidImportCase JavaScriptCase()
    {
        var definition = Workflow("javascript", Activity("javascript-node", "Elsa.Consumer", new Dictionary<string, JsonElement>
        {
            ["Value"] = Argument("JavaScript", "'40' + 2"),
        }));

        return Case(definition, [Consumer()], [], version =>
        {
            var expression = ReadPortableExpression(ReadValue(FindInput(version, "javascript-node", ValueInputKey)));
            Assert.Equal("JavaScript", expression.Language);
            Assert.Equal("'40' + 2", expression.Source);
            Assert.Empty(expression.Parameters);
            Assert.Equal(ExpressionCapabilityProfiles.BindingReadonlyV1, expression.CapabilityProfile);
        });
    }

    private static ValidImportCase LiquidCase()
    {
        const string memoryId = "legacy:liquid-input";
        var definition = Workflow(
            "liquid",
            Activity("liquid-node", "Elsa.Consumer", new Dictionary<string, JsonElement>
            {
                ["Value"] = Argument("Liquid", "{{ Variables.customer.name }}", memoryId),
            }),
            variables:
            [
                new Elsa3Variable { Id = "variable-customer", Name = "customer", TypeName = "Object" },
            ]);

        return Case(definition, [Consumer()], [memoryId], version =>
        {
            var expression = ReadPortableExpression(ReadValue(FindInput(version, "liquid-node", ValueInputKey)));
            Assert.Equal("Liquid", expression.Language);
            Assert.Equal("{{ variables.customer.name }}", expression.Source);
            var parameter = Assert.IsType<VariableExpressionParameterBinding>(expression.Parameters["variables.customer"]);
            Assert.Equal("variable-customer", parameter.VariableKey);
            Assert.Equal(ExpressionCapabilityProfiles.BindingReadonlyV1, expression.CapabilityProfile);
        });
    }

    private static ValidImportCase Case(
        Elsa3WorkflowDefinition definition,
        ActivityShape[] shapes,
        string[] legacyMemoryIds,
        Action<Elsa.Workflows.Design.Core.Contracts.IWorkflowDefinitionVersion> assertCanonical) =>
        new(definition, shapes, legacyMemoryIds, assertCanonical);

    private static ActivityShape Consumer() => ActivityShape.Create("Elsa.Consumer", inputs: ["Value"]);
    private static ActivityShape Producer() => ActivityShape.Create("Elsa.Producer", outputs: ["ReceiptId"]);

    private static string FormatDiagnostics(IEnumerable<Elsa3MigrationDiagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(x => $"{x.Code}: {x.Message}"));

    private sealed record ValidImportCase(
        Elsa3WorkflowDefinition Definition,
        ActivityShape[] Shapes,
        string[] LegacyMemoryIds,
        Action<Elsa.Workflows.Design.Core.Contracts.IWorkflowDefinitionVersion> AssertCanonical);
}
