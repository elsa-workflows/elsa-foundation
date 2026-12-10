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
        Assert.Equal(where == "embedded", definition.Root.Activities![1].AdditionalProperties["body"].TryGetProperty("nodeId", out _));
    }

    [Fact]
    public void Activities_embedded_in_a_list_or_in_another_embedded_activity_are_reached()
    {
        var source = Fixture();
        var body = source["root"]!["activities"]![1]!["body"]!;
        // A Switch embeds one activity per case; here each case activity lists or embeds another.
        body["type"] = "Elsa.Switch";
        body["cases"] = JsonNode.Parse("""
            [
              { "label": "A", "activity": { "id": "acme-a", "type": "Elsa.Sequence", "version": 1,
                  "activities": [ { "id": "acme-a1", "type": "Elsa.WriteLine", "version": 1 } ] } },
              { "label": "B", "activity": { "id": "acme-b", "type": "Elsa.While", "version": 1,
                  "body": { "id": "acme-b1", "type": "Elsa.WriteLine", "version": 1, "nodeId": null } } }
            ]
            """);

        var cases = Read(source).Root.Activities![1].AdditionalProperties["body"].GetProperty("cases");

        const string parent = "Workflow1:acme-root:acme-loop:acme-body";
        var a = cases[0].GetProperty("activity");
        Assert.Equal($"{parent}:acme-a", a.GetProperty("nodeId").GetString());
        Assert.Equal($"{parent}:acme-a:acme-a1", a.GetProperty("activities")[0].GetProperty("nodeId").GetString());
        var b = cases[1].GetProperty("activity");
        Assert.Equal($"{parent}:acme-b", b.GetProperty("nodeId").GetString());
        Assert.Equal($"{parent}:acme-b:acme-b1", b.GetProperty("body").GetProperty("nodeId").GetString());
        Assert.Single(b.GetProperty("body").EnumerateObject(), property => property.NameEquals("nodeId"));
    }

    [Theory]
    [InlineData("""{ "id": "acme-x", "type": "Elsa.WriteLine" }""", true)]
    [InlineData("""{ "id": "acme-x", "type": "Elsa.WriteLine", "nodeId": "acme-x" }""", false)]
    [InlineData("""{ "type": "Elsa.WriteLine" }""", false)]
    public void An_activity_an_embedded_activity_lists_is_one_whatever_its_shape(string listed, bool derived)
    {
        var source = Fixture();
        var body = source["root"]!["activities"]![1]!["body"]!;
        body["type"] = "Elsa.Sequence";
        body["activities"] = new JsonArray(JsonNode.Parse(listed));

        var definition = Read(source);

        Assert.Equal(derived ? "Workflow1:acme-root" : null, definition.Root.NodeId);
        if (derived)
            Assert.Equal(
                "Workflow1:acme-root:acme-loop:acme-body:acme-x",
                definition.Root.Activities![1].AdditionalProperties["body"].GetProperty("activities")[0].GetProperty("nodeId").GetString());
    }

    [Fact]
    public void An_embedded_activity_with_a_member_named_like_a_typed_value_is_still_an_activity()
    {
        var source = Fixture();
        source["root"]!["activities"]![1]!["body"]!["expression"] = JsonNode.Parse("""{ "typeName": "String", "expression": { "type": "Literal", "value": "x" } }""");

        var body = Read(source).Root.Activities![1].AdditionalProperties["body"];

        Assert.Equal("Workflow1:acme-root:acme-loop:acme-body", body.GetProperty("nodeId").GetString());
    }

    [Theory]
    [InlineData("""{ "type": "acme", "id": "acme-data", "version": 1 }""")]
    [InlineData("""{ "type": "acme", "id": "", "version": 1 }""")]
    [InlineData("""{ "type": "acme", "id": "acme-data", "version": 1, "nodeId": "acme-data" }""")]
    public void Data_shaped_like_an_activity_is_not_one_inside_a_typed_value_or_designer_metadata(string data)
    {
        var source = Fixture();
        var loop = source["root"]!["activities"]![1]!;
        loop["payload"] = JsonNode.Parse($$"""{ "typeName": "Object", "expression": { "type": "Object", "value": {{data}} } }""");
        loop["body"]!["payload"] = loop["payload"]!.DeepClone();
        loop["body"]!["metadata"] = JsonNode.Parse($$"""{ "designer": {{data}} }""");

        var derived = Read(source).Root.Activities![1];

        Assert.Equal("Workflow1:acme-root:acme-loop", derived.NodeId);
        var body = derived.AdditionalProperties["body"];
        Assert.Equal("Workflow1:acme-root:acme-loop:acme-body", body.GetProperty("nodeId").GetString());
        var expected = JsonNode.Parse(data)!.ToJsonString();
        Assert.Equal(expected, JsonNode.Parse(derived.AdditionalProperties["payload"].GetProperty("expression").GetProperty("value").GetRawText())!.ToJsonString());
        Assert.Equal(expected, JsonNode.Parse(body.GetProperty("payload").GetProperty("expression").GetProperty("value").GetRawText())!.ToJsonString());
        Assert.Equal(expected, JsonNode.Parse(body.GetProperty("metadata").GetProperty("designer").GetRawText())!.ToJsonString());
    }

    [Fact]
    public void The_text_of_a_value_beside_an_embedded_activity_is_kept_as_written()
    {
        const string written = """{"typeName":"Object","expression":{"type":"Object","value":{"note":"a < b && c == 'é'","n":1.0}}}""";
        var text = Fixture().ToJsonString().Replace("\"name\":\"acme-body\"", "\"name\":\"acme-body\",\"payload\":" + written);

        var definition = JsonSerializer.Deserialize<Elsa3WorkflowDefinition>(text, Elsa.Serialization.Core.JsonBaseline.Options)!;

        var body = definition.Root.Activities![1].AdditionalProperties["body"];
        Assert.Equal("Workflow1:acme-root:acme-loop:acme-body", body.GetProperty("nodeId").GetString());
        Assert.Equal(written, body.GetProperty("payload").GetRawText());
    }

    [Fact]
    public void A_repeated_property_name_is_kept_as_written()
    {
        var text = Fixture().ToJsonString().Replace("\"name\":\"acme-body\"", "\"name\":\"acme-body\",\"note\":{\"a\":1,\"a\":2}");

        var definition = JsonSerializer.Deserialize<Elsa3WorkflowDefinition>(text, Elsa.Serialization.Core.JsonBaseline.Options)!;

        var body = definition.Root.Activities![1].AdditionalProperties["body"];
        Assert.Equal("Workflow1:acme-root:acme-loop:acme-body", body.GetProperty("nodeId").GetString());
        Assert.Equal(2, body.GetProperty("note").EnumerateObject().Count());
    }

    [Theory]
    [InlineData("listed", "")]
    [InlineData("listed", null)]
    [InlineData("embedded", " ")]
    [InlineData("embedded", null)]
    [InlineData("embedded", "<missing>")]
    public void A_definition_with_a_blank_id_is_left_alone(string where, string? id)
    {
        var source = Fixture();
        var activity = where == "listed" ? source["root"]!["activities"]![0]! : source["root"]!["activities"]![1]!["body"]!;
        if (id == "<missing>")
            activity.AsObject().Remove("id");
        else
            activity["id"] = id;

        var definition = Read(source);

        Assert.Null(definition.Root.NodeId);
        Assert.False(definition.Root.Activities![1].AdditionalProperties["body"].TryGetProperty("nodeId", out _));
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
