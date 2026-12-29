using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa3.Migration.Tests.Support;
using Elsa3.Migration.Tooling;

namespace Elsa3.Migration.Tests;

/// <summary><c>--also-as-workflow</c> through the whole pipeline (#6850): what is exported and what the report says.</summary>
[Collection(nameof(CompositionCollection))]
public sealed class AlsoAsWorkflowRunTests
{
    private const string Reusable = "acme-enrich";

    [Fact]
    public async Task The_reusable_is_exported_as_an_activity_and_as_a_workflow_of_the_same_id()
    {
        using var host = new TestHostFolder();

        var (result, output) = await FixtureRun.RunAsync(host, export: Export(host), alsoAsWorkflow: Reusable);

        Assert.Null(result.Refusal);
        using var report = FixtureRun.ReadReport(output);
        Assert.Equal([Reusable], report.RootElement.GetProperty("options").GetProperty("alsoAsWorkflow").EnumerateArray().Select(id => id.GetString()));
        Assert.All(report.RootElement.GetProperty("definitions").EnumerateArray(), definition => Assert.True(definition.GetProperty("published").GetBoolean(), definition.ToString()));
        var exportedTo = report.RootElement.GetProperty("definitions").EnumerateArray()
            .Single(definition => definition.GetProperty("definitionId").GetString() == Reusable).GetProperty("exportedTo").GetString()!;
        var workflow = JsonNode.Parse(File.ReadAllText(Path.Combine(output, exportedTo)))!;
        Assert.Contains($"\"{Reusable}\"", workflow.ToJsonString(), StringComparison.Ordinal);
        Assert.Single(Directory.GetFiles(Path.Combine(output, "migrated"), "activities.json", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task An_id_the_export_has_no_reusable_workflow_for_stops_the_import()
    {
        using var host = new TestHostFolder();

        var (result, output) = await FixtureRun.RunAsync(host, export: Export(host), alsoAsWorkflow: "acme-typo");

        Assert.Equal(1, result.ExitCode);
        using var report = FixtureRun.ReadReport(output);
        var finding = Assert.Single(report.RootElement.GetProperty("runFindings").EnumerateArray());
        Assert.Equal("ELS3-REUSABLE-ALSO-AS-WORKFLOW-UNKNOWN", finding.GetProperty("code").GetString());
        Assert.Contains("'acme-typo'", finding.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    private static string Export(TestHostFolder host)
    {
        var export = Path.Combine(host.Root, "export");
        Directory.CreateDirectory(export);
        var dispatch = Activity("Dispatch", "Elsa.DispatchWorkflow");
        dispatch["workflowDefinitionId"] = Literal(Reusable);
        var write = Activity("Write", "Elsa.WriteLine");
        write["text"] = Literal("enriched");
        File.WriteAllText(Path.Combine(export, "caller.json"), Definition("acme-orders", reusable: false, dispatch).ToJsonString());
        File.WriteAllText(Path.Combine(export, "reusable.json"), Definition(Reusable, reusable: true, write).ToJsonString());
        return export;
    }

    private static JsonObject Definition(string id, bool reusable, JsonObject activity)
    {
        var root = Activity("Sequence1", "Elsa.Sequence");
        root["activities"] = new JsonArray(activity);
        return new()
        {
            ["id"] = $"{id}-v1",
            ["definitionId"] = id,
            ["name"] = id,
            ["createdAt"] = "2025-03-14T09:26:53.589+00:00",
            ["version"] = 1,
            ["toolVersion"] = "3.6.3.0",
            ["isLatest"] = true,
            ["isPublished"] = true,
            ["options"] = new JsonObject { ["usableAsActivity"] = reusable },
            ["root"] = root
        };
    }

    private static JsonObject Activity(string id, string type) => new() { ["id"] = id, ["nodeId"] = $"Workflow1:{id}", ["name"] = id, ["type"] = type, ["version"] = 1 };

    private static JsonObject Literal(string value) => new()
    {
        ["typeName"] = "String",
        ["expression"] = new JsonObject { ["type"] = "Literal", ["value"] = value }
    };
}
