using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Design.Validations.Core.SuspectedSecrets;
using Elsa3.Migration.Tooling;
using Elsa3.Migration.Tooling.Report;

namespace Elsa3.Migration.Tests;

/// <summary>Where the search looks. What it recognises is tested with <see cref="SuspectedSecretSearch"/>.</summary>
public sealed class SuspectedSecretScannerTests
{
    // Every value below is made up. The ones in a real token's format are put together at run time, so that a secret
    // scanner of the repository does not take them for real ones.
    private const string MadeUp = "made-up-value";
    private static readonly string Jwt = string.Join('.', "eyJhbGciOiJub25lIn0", "eyJzdWIiOiJtYWRlLXVwIn0", "bWFkZS11cA");

    [Theory]
    [InlineData("password")]
    [InlineData("ClientSecret")]
    [InlineData("api_key")]
    [InlineData("accessToken")]
    [InlineData("passwordProd")]
    [InlineData("connectionString")]
    public void A_fixed_value_in_an_input_named_after_a_credential_is_reported(string input)
    {
        var found = Assert.Single(ScanInput(input, "Literal", MadeUp));

        Assert.Equal(("orders", 3, "orders-v3", "Acme.Call", "Workflow1:Call1", input, $"$.root.activities[0].{input}", SuspectedSecretKinds.NamedValue),
            (found.DefinitionId, found.Version, found.SourceVersionId, found.ActivityType, found.NodeId, found.Field, found.Path, found.Kind));
    }

    [Fact]
    public void Variables_defaults_and_free_text_are_searched_too()
    {
        var definition = Definition("content", "Literal", "nothing here");
        definition["variables"] = JsonNode.Parse("""[{ "name": "Region", "value": "west" }, { "name": "ApiToken", "typeName": "String", "value": "made-up-value" }]""");
        definition["inputs"] = JsonNode.Parse("""[{ "name": "Password", "type": "String", "defaultValue": "made-up-value" }]""");
        definition["description"] = "Signs in at https://app:made-up-value@example.com.";
        definition["root"]!["activities"]![0]!["metadata"] = JsonNode.Parse($$"""{ "description": "Uses {{Jwt}}" }""");

        Assert.Equal(
            [
                (null, "description", "$.description"),
                (null, "Password", "$.inputs[0]"),
                ("Acme.Call", "metadata", "$.root.activities[0].metadata"),
                (null, "ApiToken", "$.variables[1]"),
            ],
            Scan(definition).OrderBy(found => found.Path, StringComparer.Ordinal).Select(found => (found.ActivityType, found.Field, found.Path)));
    }

    [Fact]
    public void An_activity_embedded_in_a_property_is_named_by_its_own_place()
    {
        var definition = Definition("content", "Literal", "nothing here");
        definition["root"]!["activities"]![0]!["body"] = JsonNode.Parse(
            """{ "id": "Inner", "nodeId": "Workflow1:Inner", "type": "Acme.Inner", "version": 1, "password": { "expression": { "type": "Literal", "value": "made-up-value" } } }""");

        var found = Assert.Single(Scan(definition));

        Assert.Equal(("Acme.Inner", "Workflow1:Inner", "password", "$.root.activities[0].body.password"), (found.ActivityType, found.NodeId, found.Field, found.Path));
    }

    [Fact]
    public void A_field_is_reported_once_per_kind_and_nothing_of_its_content_is_kept()
    {
        var body = $$"""{"{{MadeUp}}password":"{{MadeUp}}","secret":"{{MadeUp}}","next":"Bearer {{Jwt}}"}""";

        var found = ScanInput("content", "Literal", body);

        Assert.Equal([SuspectedSecretKinds.AuthorizationValue, SuspectedSecretKinds.KnownFormat, SuspectedSecretKinds.NamedValue], found.Select(item => item.Kind).Order(StringComparer.Ordinal));
        var written = JsonSerializer.Serialize(found);
        Assert.DoesNotContain(MadeUp, written, StringComparison.Ordinal);
        Assert.DoesNotContain(Jwt[..8], written, StringComparison.Ordinal);
    }

    private static IReadOnlyList<ReportSuspectedSecret> ScanInput(string input, string language, string text) => Scan(Definition(input, language, text));

    private static IReadOnlyList<ReportSuspectedSecret> Scan(JsonObject definition) =>
        SuspectedSecretScanner.Scan(JsonSerializer.SerializeToElement(definition));

    private static JsonObject Definition(string input, string language, string text) => new()
    {
        ["id"] = "orders-v3",
        ["definitionId"] = "orders",
        ["name"] = "Orders",
        ["version"] = 3,
        ["root"] = new JsonObject
        {
            ["id"] = "Flowchart1",
            ["nodeId"] = "Workflow1:Flowchart1",
            ["type"] = "Elsa.Flowchart",
            ["version"] = 1,
            ["activities"] = new JsonArray(new JsonObject
            {
                ["id"] = "Call1",
                ["nodeId"] = "Workflow1:Call1",
                ["type"] = "Acme.Call",
                ["version"] = 1,
                [input] = new JsonObject { ["typeName"] = "String", ["expression"] = new JsonObject { ["type"] = language, ["value"] = text } }
            })
        }
    };
}
