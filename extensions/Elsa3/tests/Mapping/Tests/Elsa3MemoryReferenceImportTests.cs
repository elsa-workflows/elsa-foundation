using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa3.Mapping.Services;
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
    [InlineData("combined")]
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
        "combined" => CombinedCase(),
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
                new Elsa3Variable { Id = "variable-total", Name = "total", TypeName = "Int32", Value = "0" },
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
        const string producerMemoryId = "legacy:receipt-result";
        var producer = Activity("producer", "Elsa.Producer", new Dictionary<string, JsonElement>
        {
            ["ReceiptId"] = MemoryReference(producerMemoryId),
        });
        // Elsa 3 JavaScript has no getOutput; a consumer reads a prior result through its own memory reference.
        var consumer = Activity("consumer", "Elsa.Consumer", new Dictionary<string, JsonElement>
        {
            ["Value"] = MemoryReference(producerMemoryId),
        });
        var definition = Workflow("result", Activity("root", "Elsa.Sequence", children: [producer, consumer]));

        return Case(definition, [Producer(), Consumer()], [producerMemoryId], version =>
        {
            var value = ReadValue(FindInput(version, "consumer", ValueInputKey));
            Assert.Equal("ActivityResult", value.ExpressionType);
            Assert.Equal("producer", GetProperty(value.Value, "producerNodeId").GetString());
            Assert.Equal("key:receipt-id", GetProperty(value.Value, "projectionKey").GetString());
        });
    }

    private static ValidImportCase LoopCase()
    {
        const string memoryId = "legacy:loop-item";
        var loopBody = Activity("loop-body", "Elsa.Consumer", new Dictionary<string, JsonElement>
        {
            ["Value"] = MemoryReference(memoryId),
        });
        // Elsa 3 serializes a ForEach body in its `body` port; Elsa 4 reads the current item from the loop's scoped
        // `currentItem` variable, declared by the loop node.
        var loop = Activity("loop", "Elsa.ForEach", new Dictionary<string, JsonElement>
        {
            ["CurrentValue"] = MemoryReference(memoryId),
            ["Body"] = JsonSerializer.SerializeToElement(loopBody, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
        });
        var definition = Workflow("loop", loop);

        // A dynamic input: a loop item into a typed one is refused (#4898).
        return Case(definition, [ActivityShape.Create("Elsa.Consumer", inputs: ["Value"], inputType: "Object")], [memoryId], version =>
        {
            var value = ReadValue(FindInput(version, "loop-body", ValueInputKey));
            Assert.Equal("Variable", value.ExpressionType);
            Assert.Equal("loop", GetProperty(value.Value, "declaringScopeId").GetString());
            Assert.Equal("currentItem", GetProperty(value.Value, "referenceKey").GetString());
        });
    }

    private static ValidImportCase JavaScriptCase()
    {
        var definition = Workflow("javascript", Activity("javascript-node", "Elsa.Consumer", new Dictionary<string, JsonElement>
        {
            ["Value"] = Argument("JavaScript", "40 + 2"),
        }));

        return Case(definition, [Consumer()], [], version =>
        {
            var expression = ReadPortableExpression(ReadValue(FindInput(version, "javascript-node", ValueInputKey)));
            Assert.Equal("JavaScript", expression.Language);
            Assert.Equal("40 + 2", expression.Source);
            Assert.Empty(expression.Parameters);
            Assert.Equal(ExpressionCapabilityProfiles.BindingReadonlyV1, expression.CapabilityProfile);
        });
    }

    private static ValidImportCase CombinedCase()
    {
        const string memoryId = "legacy:combined";
        var transform = Activity("transform", "Elsa.Transform", new Dictionary<string, JsonElement>
        {
            ["Value"] = Argument("Literal", "seed", memoryId),
        });
        var consumer = Activity("consumer", "Elsa.Consumer", new Dictionary<string, JsonElement>
        {
            ["Value"] = MemoryReference(memoryId),
        });
        var definition = Workflow("combined", Activity("root", "Elsa.Sequence", children: [transform, consumer]));

        return Case(
            definition,
            [ActivityShape.Create("Elsa.Transform", inputs: ["Value"], outputs: ["Value"]), Consumer()],
            [memoryId],
            version =>
            {
                var input = ReadValue(FindInput(version, "transform", ValueInputKey));
                Assert.Equal("Literal", input.ExpressionType);
                Assert.Equal("seed", input.Value.GetString());

                var result = ReadValue(FindInput(version, "consumer", ValueInputKey));
                Assert.Equal("ActivityResult", result.ExpressionType);
                Assert.Equal("transform", GetProperty(result.Value, "producerNodeId").GetString());
                Assert.Equal("key:value", GetProperty(result.Value, "projectionKey").GetString());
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

    [Theory]
    [InlineData("String", "System.Text.Json.Nodes.JsonObject", false)]
    [InlineData("Int32", "JsonArray", false)]
    [InlineData("JsonArray", "JsonObject", false)]
    [InlineData("JsonObject", "JsonObject", true)]
    [InlineData("Object", "JsonObject", true)]
    public async Task A_result_whose_declared_json_shape_never_fits_the_input_is_refused(string produced, string expected, bool converts)
    {
        // Spec 1228 FR-021c: what publication refuses by the two declarations alone is refused at import.
        const string memoryId = "legacy:shaped";
        var producer = Activity("producer", "Elsa.Producer", new Dictionary<string, JsonElement> { ["ReceiptId"] = MemoryReference(memoryId) });
        var consumer = Activity("consumer", "Elsa.Consumer", new Dictionary<string, JsonElement>
        {
            ["Value"] = JsonSerializer.SerializeToElement(new { typeName = "Object", memoryReference = new { id = memoryId } })
        });
        var fixture = new Elsa3MemoryReferenceImportFixture(
            ActivityShape.Create("Elsa.Producer", outputs: ["ReceiptId"], outputType: produced),
            ActivityShape.Create("Elsa.Consumer", inputs: ["Value"], inputType: expected));

        var result = await fixture.ImportAsync(Workflow("shaped", Activity("root", "Elsa.Sequence", children: [producer, consumer])), "shaped.json");

        Assert.Equal(converts, result.Succeeded);
        if (!converts)
            Assert.Equal(Elsa3ImportDiagnosticCodes.IncompatibleValue, Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError).Code);
    }

    private static ActivityShape Consumer() => ActivityShape.Create("Elsa.Consumer", inputs: ["Value"]);
    private static ActivityShape Producer() => ActivityShape.Create("Elsa.Producer", outputs: ["ReceiptId"]);
    private static ActivityShape ForEach() => ActivityShape.Create("Elsa.ForEach", outputs: ["CurrentValue"]);

    private static string FormatDiagnostics(IEnumerable<Elsa3MigrationDiagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(x => $"{x.Code}: {x.Message}"));

    private sealed record ValidImportCase(
        Elsa3WorkflowDefinition Definition,
        ActivityShape[] Shapes,
        string[] LegacyMemoryIds,
        Action<Elsa.Workflows.Design.Core.Contracts.IWorkflowDefinitionVersion> AssertCanonical);
}
