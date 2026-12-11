using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Services;
using Elsa.Activities.Graph.Design.Services;
using Elsa.Primitives.Diagnostics;
using Xunit;

namespace Elsa.Activities.Graph.Tests;

/// <summary>
/// Spec 1244: a graph body holds Set of its own variables, Correlate and Set Name beside Set Output (FR-001, FR-005), and
/// keeps refusing every other intrinsic (FR-006). Draft validation; compilation, placement and runs are covered end to end
/// by the Elsa 3 import tests and the runtime's GraphBodyIntrinsicWriteTests.
/// </summary>
public sealed partial class GraphActivityProviderTests
{
    private static readonly GraphActivityProvider IntrinsicProvider = new(
        new TestActivityStructureService(), new ActivityContractAuthoringValidator(new TestContractCapabilityCatalog()));

    [Theory]
    [InlineData("elsa.intrinsic.set-correlation-id@1", "setCorrelationId")]
    [InlineData("elsa.intrinsic.set-instance-name@1", "setInstanceName")]
    public async Task Correlate_and_set_name_are_accepted_in_a_body(string versionId, string kind)
    {
        var manifest = IntrinsicManifest(Intrinsic("identity", versionId, kind, """[{"referenceKey":"value","value":{"expressionType":"Literal","value":"order-7"}}]"""));

        var diagnostics = await IntrinsicProvider.ValidateAsync(manifest, TotalContract());

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Correlate_without_a_value_is_refused_on_its_node()
    {
        var manifest = IntrinsicManifest(Intrinsic("identity", "elsa.intrinsic.set-correlation-id@1", "setCorrelationId", "[]"));

        var diagnostics = await IntrinsicProvider.ValidateAsync(manifest, TotalContract());

        var error = Assert.Single(diagnostics, x => x.Code == "activity.graph.identity-intrinsic-invalid");
        Assert.Equal("identity", error.Location?.ReferenceKey);
    }

    [Theory]
    [InlineData("elsa.intrinsic.finish@1", "finish", "outcome")]
    [InlineData("elsa.intrinsic.return@1", "return", "value")]
    public async Task Every_other_intrinsic_stays_refused_and_the_message_lists_what_is_supported(string versionId, string kind, string input)
    {
        var manifest = IntrinsicManifest(Intrinsic("other", versionId, kind, "[{\"referenceKey\":\"" + input + "\",\"value\":{\"expressionType\":\"Literal\",\"value\":\"x\"}}]"));

        var diagnostics = await IntrinsicProvider.ValidateAsync(manifest, TotalContract());

        var error = Assert.Single(diagnostics, x => x.Code == "activity.graph.intrinsic-unsupported");
        Assert.Contains("Correlate and Set Name", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unordered_body_sets_of_one_graph_variable_warn_with_the_intrinsics_as_writers()
    {
        // US1 AS6, FR-007.
        var set = """
            { "nodeId": "ID", "activityVersionId": "elsa.intrinsic.set@1", "inputs": [{ "referenceKey": "value", "value": { "expressionType": "Literal", "value": 1 } }], "outputs": [],
              "intrinsic": { "kind": "set", "valueType": { "alias": "Int64", "collectionKind": "Single" }, "variable": { "referenceKey": "running-total", "declaringScopeId": "workflow" } } }
            """;
        var root = $$"""
            { "nodeId": "root", "activityVersionId": "activity-ver-root", "inputs": [], "outputs": [],
              "structure": { "kind": "elsa.parallel.structure", "schemaVersion": "1.0.0", "payload": { "branches": [
                { "name": "left", "activity": {{set.Replace("ID", "first", StringComparison.Ordinal)}} },
                { "name": "right", "activity": {{set.Replace("ID", "second", StringComparison.Ordinal)}} }
              ] } } }
            """;

        var diagnostics = await WriteOrderProvider.ValidateAsync(TotalManifest(root), TotalContract());

        var warning = Assert.Single(diagnostics, x => x.Code == "activity.graph.unordered-variable-write");
        Assert.Equal(ActivityDiagnosticSeverity.Warning, warning.Severity);
        Assert.Contains("'first', 'second'", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(diagnostics, x => x.Severity == ActivityDiagnosticSeverity.Error);
    }

    private static string Intrinsic(string nodeId, string versionId, string kind, string inputs) => $$"""
        { "nodeId": "{{nodeId}}", "activityVersionId": "{{versionId}}", "inputs": {{inputs}}, "outputs": [], "intrinsic": { "kind": "{{kind}}"{{(kind is "finish" or "control" ? "" : ", \"valueType\": { \"alias\": \"String\", \"collectionKind\": \"Single\" }")}} } }
        """;

    private static ActivityProviderManifest IntrinsicManifest(string child) => TotalManifest($$"""
        { "nodeId": "root", "activityVersionId": "activity-ver-root", "inputs": [], "outputs": [],
          "structure": { "kind": "Sequence", "schemaVersion": "1", "payload": { "activities": [ {{child}} ] } } }
        """);
}
