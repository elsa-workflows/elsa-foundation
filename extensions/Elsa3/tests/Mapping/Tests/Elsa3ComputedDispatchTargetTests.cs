using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// Spec 1255 FR-018 to FR-022: an Elsa 3 DispatchWorkflow, ExecuteWorkflow or BulkDispatchWorkflows whose
/// <c>workflowDefinitionId</c> is an expression converts with that expression as the target, and says what that means.
/// </summary>
public sealed class Elsa3ComputedDispatchTargetTests
{
    private const string Script = "return getAcmeSettings().handlerId;";

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Targets =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["acme-handle-order"] = ["OrderId"] };

    [Theory]
    [InlineData("Elsa.DispatchWorkflow")]
    [InlineData("Elsa.ExecuteWorkflow")]
    public async Task A_computed_target_converts_with_the_expression_as_the_target(string type)
    {
        var result = await ConvertAsync(Sequence("root", Activity("dispatch", type, ("workflowDefinitionId", Expression("JavaScript", Script)))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var target = Input(Node(result.Value!.State, "dispatch"), "WorkflowDefinitionId");
        Assert.Equal("JavaScript", target.Value.ExpressionType);
        Assert.Contains("variables.AcmeSettings", Source(target), StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);

        var warning = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.DispatchTargetComputed);
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal("dispatch", warning.Metadata["ActivityNodeId"]);
        // FR-019, in order: chosen when the step runs and which version; reach; nothing checked.
        var version = warning.Message.IndexOf("starts the version that is published at that moment", StringComparison.Ordinal);
        var reach = warning.Message.IndexOf("can start any workflow published in the tenant", StringComparison.Ordinal);
        var unchecked_ = warning.Message.IndexOf("could not check the workflow or the inputs", StringComparison.Ordinal);
        Assert.True(version >= 0 && reach > version && unchecked_ > reach, warning.Message);
        Assert.Contains("published in the Elsa 4 host under the same definition id", warning.Guidance, StringComparison.Ordinal);
        Assert.Contains("spelled exactly as declared", warning.Guidance, StringComparison.Ordinal);
        Assert.Contains("faults the step, as in Elsa 3", warning.Guidance, StringComparison.Ordinal);
        // Reports carry no input text.
        Assert.DoesNotContain("getAcmeSettings", warning.Message + warning.Guidance, StringComparison.Ordinal);
        Assert.DoesNotContain("handlerId", warning.Message + warning.Guidance, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_literal_target_raises_no_computed_target_warning()
    {
        var result = await ConvertAsync(Sequence("root", Activity("dispatch", "Elsa.DispatchWorkflow", ("workflowDefinitionId", Literal("acme-handle-order")))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("acme-handle-order", Text(Input(Node(result.Value!.State, "dispatch"), "WorkflowDefinitionId")));
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.DispatchTargetComputed);
    }

    [Fact]
    public async Task A_literal_input_map_of_a_computed_target_is_carried_unchecked()
    {
        // #5808 checks a literal map against the target of the same import; a computed target names none (FR-020).
        var result = await ConvertAsync(Sequence("root", Activity("dispatch", "Elsa.DispatchWorkflow",
            ("workflowDefinitionId", Expression("JavaScript", Script)),
            ("input", Literal("""{"orderid":1,"Debug":true}""", "ObjectDictionary")))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal("""{"orderid":1,"Debug":true}""", Text(Input(Node(result.Value!.State, "dispatch"), "Inputs")));
        Assert.DoesNotContain(result.Diagnostics, diagnostic =>
            diagnostic.Code is Elsa3ActivityDiagnosticCodes.DispatchInputUndeclared or Elsa3ActivityDiagnosticCodes.LiteralKeyRewritten);
    }

    [Fact]
    public async Task An_expression_input_map_of_a_computed_target_keeps_its_own_warning()
    {
        var result = await ConvertAsync(Sequence("root", Activity("dispatch", "Elsa.DispatchWorkflow",
            ("workflowDefinitionId", Expression("JavaScript", Script)),
            ("input", Expression("JavaScript", "return { OrderId: 1 };", "ObjectDictionary")))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.DispatchInputNames);
        Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.DispatchTargetComputed);
    }

    [Theory]
    [InlineData("Elsa.DispatchWorkflow")]
    [InlineData("Elsa.ExecuteWorkflow")]
    [InlineData("Elsa.BulkDispatchWorkflows")]
    public async Task An_empty_target_expression_is_refused(string type)
    {
        var result = await ConvertAsync(Sequence("root", Activity("dispatch", type,
            ("workflowDefinitionId", Expression("JavaScript", "  ")),
            ("items", Expression("JavaScript", "return getLines();", "Object")))));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
        Assert.Contains("empty expression, which names no workflow", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.DispatchTargetComputed);
    }

    [Theory]
    [InlineData("Elsa.DispatchWorkflow", """{"typeName":"String","memoryReference":{"id":"acme-reference"}}""")]
    [InlineData("Elsa.ExecuteWorkflow", """{"typeName":"String","memoryReference":{"id":"acme-reference"}}""")]
    [InlineData("Elsa.BulkDispatchWorkflows", """{"typeName":"String","memoryReference":{"id":"acme-reference"}}""")]
    public async Task A_target_bound_to_no_script_is_refused(string type, string target)
    {
        // Bound by a memory reference only, with no literal and no script: nothing names the workflow, so it is no computed target.
        var result = await ConvertAsync(Sequence("root", Activity("dispatch", type,
            ("workflowDefinitionId", JsonDocument.Parse(target).RootElement.Clone()),
            ("items", Expression("JavaScript", "return getLines();", "Object")))));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.ValueOutsideContract);
        Assert.Contains("neither a literal id nor an expression that gives one", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.DispatchTargetComputed);
    }

    // ── Bulk Dispatch Workflows (FR-021) ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_bulk_dispatch_with_a_computed_target_converts_and_reports_what_differs()
    {
        var result = await ConvertAsync(Bulk());

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var dispatch = Node(result.Value!.State, "bulk.dispatch");
        var target = Input(dispatch, "WorkflowDefinitionId");
        Assert.Equal("JavaScript", target.Value.ExpressionType);
        Assert.Contains("variables.AcmeSettings", Source(target), StringComparison.Ordinal);
        Assert.Equal("true", Text(Input(dispatch, "WaitForCompletion")));
        Assert.DoesNotContain(dispatch.Inputs, input => input.ReferenceKey == "CancelChildOnParentCancellation");
        Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.WaitedChildCancelledWithParent);
        // Nothing that needs the target's declared inputs is asked for.
        Assert.DoesNotContain(result.Diagnostics, diagnostic =>
            diagnostic.Code is Elsa3ActivityDiagnosticCodes.BulkDispatchTargetUnknown or Elsa3ActivityDiagnosticCodes.ValueOutsideContract);

        Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.DispatchTargetComputed);
        Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.BulkDispatchCapped);
        var itemInputs = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.BulkDispatchItemInputs);
        Assert.StartsWith("Each child is passed every member of its item", itemInputs.Message, StringComparison.Ordinal);
        var warning = Assert.Single(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.BulkDispatchTargetComputed);
        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Warning, warning.Severity);
        // The architect's requirement on this text (2026-12-07): it publishes, and what faults until Items is changed.
        Assert.Contains("The workflow publishes.", warning.Message, StringComparison.Ordinal);
        Assert.Contains("will fault its dispatch until the Items expression is changed", warning.Message, StringComparison.Ordinal);
        Assert.Contains("Before: Items is 'return getAcmeOrders();'", warning.Guidance, StringComparison.Ordinal);
        foreach (var difference in new[]
                 {
                     "(1) A member the chosen workflow does not declare faults that item's dispatch",
                     "(2) A member spelled in another letter case than the declared input faults that item's dispatch",
                     "(3) An item that is not an object is always passed under the item key ('Item')",
                     "(4) The expression is evaluated for each item"
                 })
            Assert.Contains(difference, warning.Message, StringComparison.Ordinal);
        Assert.Contains("return getAcmeOrders().map(order => ({ OrderId: order.orderId }));", warning.Guidance, StringComparison.Ordinal);
        Assert.DoesNotContain("getAcmeSettings", warning.Message + warning.Guidance, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"orderId":7,"note":"x"}""", """{"orderId":7,"note":"x"}""")]
    [InlineData("7", """{"Item":7}""")]
    [InlineData("null", """{"Item":null}""")]
    [InlineData("[1,2]", """{"Item":[1,2]}""")]
    public async Task The_per_item_inputs_of_a_computed_target_are_the_item_unfiltered(string item, string expected)
    {
        var inputs = await InputsAsync(Bulk());

        Assert.Equal(expected, (await EvaluateInputsAsync(inputs, item)).GetRawText());
    }

    [Fact]
    public async Task A_static_input_map_of_a_computed_target_is_carried_unchecked_and_the_item_wins_a_clash()
    {
        var inputs = await InputsAsync(Bulk(("input", Literal("""{"region":"acme-north","orderId":0}""", "ObjectDictionary"))));

        Assert.Equal(
            """{"region":"acme-north","orderId":7}""",
            (await EvaluateInputsAsync(inputs, """{"orderId":7}""")).GetRawText());
    }

    [Fact]
    public async Task A_custom_item_key_of_a_computed_target_is_used_for_an_item_that_is_not_an_object()
    {
        var inputs = await InputsAsync(Bulk(("defaultItemInputKey", Literal("Order"))));

        Assert.Equal("""{"Order":7}""", (await EvaluateInputsAsync(inputs, "7")).GetRawText());
    }

    private static Elsa3Activity Bulk(params (string Name, JsonElement Value)[] overrides)
    {
        var members = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["workflowDefinitionId"] = Expression("JavaScript", Script),
            ["items"] = Expression("JavaScript", "return getLines();", "Object")
        };
        foreach (var (name, value) in overrides)
            members[name] = value;
        return Sequence("root", Activity("bulk", "Elsa.BulkDispatchWorkflows", members.Select(member => (member.Key, member.Value)).ToArray()));
    }

    private static async Task<ExpressionDefinition> InputsAsync(Elsa3Activity root)
    {
        var result = await ConvertAsync(root);
        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        var argument = Input(Node(result.Value!.State, "bulk.dispatch"), "Inputs");
        return (argument.Value.Value is JsonElement element ? element : JsonSerializer.SerializeToElement(argument.Value.Value))
            .Deserialize<ExpressionDefinition>(Elsa.Serialization.Core.JsonBaseline.Options)!;
    }

    private static Task<JsonElement> EvaluateInputsAsync(ExpressionDefinition inputs, string itemJson) =>
        PortableJavaScript.EvaluateAsync(inputs, new Dictionary<string, JsonElement> { ["currentItem"] = JsonDocument.Parse(itemJson).RootElement.Clone() });

    private static Task<Elsa3MigrationResult<Elsa3ConvertedDefinition>> ConvertAsync(Elsa3Activity root) =>
        ConversionServices.ConvertAsync(
            RealActivityCatalog.Create(),
            ConversionServices.Definition(root, variables: [Variable("AcmeSettings"), Variable("Lines")]),
            dispatchTargetInputs: Targets,
            bulkDispatchTargetInputs: Targets);

    private static Elsa3Variable Variable(string name) => new() { Id = $"id-{name}", Name = name, TypeName = "Object" };
}
