using System.Text.Json;
using Elsa3.Migration.Tests.Support;
using Elsa3.Migration.Tooling;

namespace Elsa3.Migration.Tests;

/// <summary>
/// #6468: a workflow that uses a reusable workflow publishes when a Run JavaScript activity in that reusable workflow
/// reads or writes a member by a key only known at run time, uses the constructor member, or uses Object as a value.
/// </summary>
[Collection(nameof(CompositionCollection))]
public sealed class ReusableScriptMemberKeyTests
{
    [Theory]
    [InlineData("var payload = {}; var key = 'a'; payload[key] = 1; return payload;")]
    [InlineData("var payload = {}; return payload.constructor === Array;")]
    [InlineData("var payload = { a: 1 }; return Object.keys(payload).map(function (key) { return payload[key]; });")]
    public async Task A_workflow_using_a_reusable_whose_script_has_a_run_time_member_key_publishes(string script)
    {
        using var report = await AssessAsync(script);

        var definitions = Definitions(report.RootElement);
        Assert.True(definitions["acme-builder"].GetProperty("published").GetBoolean(), definitions["acme-builder"].GetRawText());
        Assert.True(definitions["acme-api"].GetProperty("published").GetBoolean(), definitions["acme-api"].GetRawText());
        Assert.Empty(Errors(definitions["acme-api"]));
    }

    [Fact]
    public async Task A_reusable_whose_script_runs_text_as_code_stays_refused_at_the_script()
    {
        using var report = await AssessAsync("return Function('return 1')();");

        var definitions = Definitions(report.RootElement);
        var builder = definitions["acme-builder"];
        Assert.False(builder.GetProperty("published").GetBoolean(), builder.GetRawText());
        Assert.Contains(Errors(builder), error => error.GetProperty("message").GetString()!.Contains("Function", StringComparison.Ordinal));
        Assert.False(definitions["acme-api"].GetProperty("published").GetBoolean());
        Assert.DoesNotContain(Errors(definitions["acme-api"]), error => error.GetProperty("code").GetString() == "VF-STATE-002");
    }

    // #6477: a script the reusable publishes with and its caller is refused for is reported on the caller, and the
    // finding names the reusable workflow and the activity that holds the script.
    [Fact]
    public async Task A_caller_refused_for_a_script_in_a_reusable_names_the_reusable_and_the_activity()
    {
        using var report = await AssessAsync("return Reflect.ownKeys({});");

        var definitions = Definitions(report.RootElement);
        Assert.True(definitions["acme-builder"].GetProperty("published").GetBoolean(), definitions["acme-builder"].GetRawText());
        var api = definitions["acme-api"];
        Assert.False(api.GetProperty("published").GetBoolean(), api.GetRawText());
        var finding = Assert.Single(Errors(api), error => error.GetProperty("code").GetString() == "VF-STATE-002");
        // The finding is located at the caller's activity that uses the reusable; its message names the reusable's activity.
        Assert.Equal("Workflow1:Use", finding.GetProperty("nodeId").GetString());
        Assert.StartsWith("Step 'Workflow1:Script' of reusable workflow 'AcmeBuilder' (definition 'acme-builder') cannot use the workflow's outputs, correlation ID or instance name.",
            finding.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.EndsWith("(Elsa 4 path: Workflow1:Use/variables)", finding.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    private static async Task<JsonDocument> AssessAsync(string script)
    {
        using var host = new TestHostFolder();
        var export = Path.Combine(host.Root, "export");
        Directory.CreateDirectory(export);
        File.WriteAllText(Path.Combine(export, "builder.json"), Definition("acme-builder", reusable: true, ScriptNode("Script", script)));
        File.WriteAllText(Path.Combine(export, "api.json"), Definition("acme-api", reusable: false, ReusableNode("Use", "acme-builder")));
        var (result, output) = await FixtureRun.RunAsync(host, MigrationCommand.Assess, export);
        Assert.Null(result.Refusal);
        return FixtureRun.ReadReport(output);
    }

    private static Dictionary<string, JsonElement> Definitions(JsonElement root) =>
        root.GetProperty("definitions").EnumerateArray()
            .ToDictionary(definition => definition.GetProperty("definitionId").GetString()!, definition => definition.Clone());

    private static JsonElement[] Errors(JsonElement definition) =>
        definition.GetProperty("findings").EnumerateArray().Where(finding => finding.GetProperty("severity").GetString() == "error").ToArray();

    private static string Definition(string definitionId, bool reusable, string activity) => $$"""
        {
          "id": "{{definitionId}}-v1",
          "definitionId": "{{definitionId}}",
          "name": "{{Name(definitionId)}}",
          "version": 1,
          "toolVersion": "3.6.3.0",
          "variables": [],
          "inputs": [],
          "outputs": [],
          "outcomes": [],
          "customProperties": {},
          "isLatest": true,
          "isPublished": true,
          "options": { "usableAsActivity": {{(reusable ? "true" : "false")}}, "autoUpdateConsumingWorkflows": false },
          "root": {
            "id": "Flowchart1", "nodeId": "Workflow1:Flowchart1", "name": "Flowchart1", "type": "Elsa.Flowchart", "version": 1,
            "activities": [{{activity}}],
            "connections": [],
            "variables": []
          }
        }
        """;

    private static string ReusableNode(string id, string targetDefinitionId) => $$"""
        {
          "id": "{{id}}", "nodeId": "Workflow1:{{id}}", "name": "{{id}}", "type": "{{Name(targetDefinitionId)}}", "version": 1,
          "workflowDefinitionId": "{{targetDefinitionId}}",
          "workflowDefinitionVersionId": "{{targetDefinitionId}}-v1",
          "latestAvailablePublishedVersion": 1,
          "latestAvailablePublishedVersionId": "{{targetDefinitionId}}-v1"
        }
        """;

    private static string ScriptNode(string id, string script) => $$"""
        {
          "id": "{{id}}", "nodeId": "Workflow1:{{id}}", "name": "{{id}}", "type": "Elsa.RunJavaScript", "version": 1,
          "script": { "typeName": "String", "expression": { "type": "Literal", "value": "{{script}}" } }
        }
        """;

    // Elsa 3 names a reusable's activity type after the definition's name.
    private static string Name(string definitionId) =>
        string.Concat(definitionId.Split('-').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
}
