using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa3.Activities.Design.Import.Models;
using Elsa3.Activities.Design.Import.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;
using static Elsa3.Mapping.Tests.Support.Elsa3FlowchartFixtures;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #6319: an older Elsa 3 export writes ids but no node ids. They are derived as Elsa 3 derived them on load (elsa-core
/// 3.x <c>ActivityNode.NodeId</c>): the workflow wrapper <c>Workflow1</c>, then the path of ids down the tree, through an
/// activity a property embeds too. A definition that mixes present and absent node ids stays refused.
/// </summary>
public sealed class Elsa3DerivedNodeIdTests
{
    private static readonly JsonSerializerOptions Elsa3Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Node_ids_are_the_path_of_ids_from_the_workflow()
    {
        var definition = Load("no-node-ids");

        Assert.Equal("Workflow1:acme-root", definition.Root.NodeId);
        Assert.Equal(
            ["Workflow1:acme-root:acme-greet", "Workflow1:acme-root:acme-loop", "Workflow1:acme-root:acme-bye"],
            definition.Root.Activities!.Select(activity => activity.NodeId));
        var body = definition.Root.Activities![1].AdditionalProperties["body"];
        Assert.Equal("Workflow1:acme-root:acme-loop:acme-body", body.GetProperty("nodeId").GetString());
        // A typed value holds data: no node id is written into it.
        Assert.False(body.GetProperty("text").TryGetProperty("nodeId", out _));
    }

    [Fact]
    public void The_workflow_takes_the_first_free_id_as_Elsa_3_named_it()
    {
        var source = Fixture();
        source["root"]!["activities"]![0]!["id"] = "Workflow1";
        source["root"]!["activities"]![2]!["id"] = "Workflow2";

        var definition = Read(source);

        Assert.Equal("Workflow3:acme-root", definition.Root.NodeId);
        Assert.Equal("Workflow3:acme-root:Workflow1", definition.Root.Activities![0].NodeId);
    }

    [Fact]
    public void Node_ids_an_export_writes_are_kept()
    {
        var definition = Load("script-done");

        Assert.Equal("root", definition.Root.NodeId);
        Assert.Equal("plain", definition.Root.Activities![0].NodeId);
    }

    [Theory]
    [InlineData("listed")]
    [InlineData("embedded")]
    public void A_definition_that_mixes_present_and_absent_node_ids_is_left_alone(string where)
    {
        var source = Fixture();
        if (where == "listed")
            source["root"]!["activities"]![0]!["nodeId"] = "acme-greet";
        else
            source["root"]!["activities"]![1]!["body"]!["nodeId"] = "acme-body";

        var definition = Read(source);

        Assert.Null(definition.Root.NodeId);
        Assert.Null(definition.Root.Activities![2].NodeId);
    }

    [Fact]
    public async Task The_import_analysis_accepts_derived_node_ids_and_refuses_a_mix()
    {
        var analyzer = new ReusableActivityCollectionAnalyzer();
        var mixed = Fixture();
        mixed["id"] = "acme-mixed-v1";
        mixed["definitionId"] = "acme-mixed";
        mixed["root"]!["activities"]![0]!["nodeId"] = "acme-greet";

        var plan = await analyzer.AnalyzeAsync(new ReusableActivityImportCollection("acme", [Read(Fixture()), Read(mixed)]));

        var derived = Assert.Single(plan.Items, item => item.SourceVersionId == "acme-legacy-v1");
        Assert.DoesNotContain(derived.Diagnostics, diagnostic => diagnostic.Code == ReusableActivityImportDiagnosticCodes.InvalidSource);
        var refused = Assert.Single(plan.Items, item => item.SourceVersionId == "acme-mixed-v1");
        Assert.Contains(refused.Diagnostics, diagnostic => diagnostic.Code == ReusableActivityImportDiagnosticCodes.InvalidSource);
    }

    [Fact]
    public async Task A_definition_without_node_ids_converts_with_stable_node_ids()
    {
        var first = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), Load("no-node-ids"));
        var second = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), Load("no-node-ids"));

        Assert.True(first.Succeeded, Describe(first.Diagnostics));
        Assert.Equal(
            ["Workflow1:acme-root:acme-greet:Done->Workflow1:acme-root:acme-loop", "Workflow1:acme-root:acme-loop:Done->Workflow1:acme-root:acme-bye"],
            Connections(first.Value!.State.RootActivity!));
        Assert.Equal(Connections(first.Value.State.RootActivity!), Connections(second.Value!.State.RootActivity!));
        Assert.Equal("Workflow1:acme-root:acme-loop:acme-body", Node(first.Value.State, "Workflow1:acme-root:acme-loop:acme-body").NodeId);
    }

    private static JsonNode Fixture() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Flowcharts", "no-node-ids.json")))!;

    private static Elsa3WorkflowDefinition Read(JsonNode source) =>
        source.Deserialize<Elsa3WorkflowDefinition>(Elsa3Json)!;
}
