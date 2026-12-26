using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa3.Migration.Tests.Support;
using Elsa3.Migration.Tooling;

namespace Elsa3.Migration.Tests;

/// <summary>
/// #6315 through the whole pipeline: every publication failure says why in <c>report.json</c>, a workflow whose dispatch
/// target did not publish is blocked by it, and a dispatcher that comes before its target in the run still publishes.
/// </summary>
[Collection(nameof(CompositionCollection))]
public sealed class PublishFailureRunTests
{
    private const string Sentinel = "SENTINEL-1237";

    [Fact]
    public async Task Assess_reports_why_each_publication_failed()
    {
        using var host = new TestHostFolder();
        var export = Path.Combine(host.Root, "export");
        Directory.CreateDirectory(export);
        // a-caller dispatches z-target, which publishes later in the run; b-caller dispatches y-broken, which does not convert.
        Write(export, Definition("a-caller", Dispatch("z-target")));
        Write(export, Definition("z-target", WriteLine()));
        // A chain imported against its order: k-chain dispatches m-chain, which dispatches n-chain.
        Write(export, Definition("k-chain", Dispatch("m-chain")));
        Write(export, Definition("m-chain", Dispatch("n-chain")));
        Write(export, Definition("n-chain", WriteLine()));
        Write(export, Definition("b-caller", Dispatch("y-broken")));
        Write(export, Definition("y-broken", Activity("Unknown", "Acme.NotAnActivity")));
        Write(export, Definition("c-coded", WriteLine()));
        Write(export, Definition("d-uncoded", WriteLine()));
        host.WriteLocalSettings("""
            { "CShells": { "Shells": { "default": { "Features": { "AcmeElsa3MigrationFixture": {
              "RefuseCompileOf": "c-coded:coded,d-uncoded:uncoded" } } } } } }
            """);

        var (result, output) = await FixtureRun.RunAsync(host, MigrationCommand.Assess, export: export);

        Assert.Null(result.Refusal);
        var json = File.ReadAllText(Path.Combine(output, "report.json"));
        Assert.DoesNotContain(Sentinel, json, StringComparison.Ordinal);
        Assert.DoesNotContain("ELS3-RECONCILE-PUBLISH-FAILED", json, StringComparison.Ordinal);
        using var report = JsonDocument.Parse(json);
        var definitions = report.RootElement.GetProperty("definitions").EnumerateArray()
            .ToDictionary(definition => definition.GetProperty("definitionId").GetString()!, definition => definition);

        Assert.True(definitions["z-target"].GetProperty("published").GetBoolean());
        Assert.True(definitions["a-caller"].GetProperty("published").GetBoolean(), "a dispatcher before its target is published once the target is");
        foreach (var link in new[] { "k-chain", "m-chain", "n-chain" })
            Assert.True(definitions[link].GetProperty("published").GetBoolean(), $"{link} of a dispatch chain did not publish");

        var blocked = definitions["b-caller"];
        Assert.False(blocked.GetProperty("published").GetBoolean());
        Assert.Equal(["y-broken-v1"], blocked.GetProperty("blockedBy").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(["ELS3-MIGRATION-DISPATCH-TARGET-NOT-PUBLISHED"], ErrorCodes(blocked));

        var coded = Assert.Single(Errors(definitions["c-coded"]));
        Assert.Equal(("VF-ACME-001", "publish", "Workflow1:Write"), (coded.GetProperty("code").GetString(), coded.GetProperty("stage").GetString(), coded.GetProperty("nodeId").GetString()));
        Assert.Equal("Activity node 'Workflow1:Write' input 'Amount' has a default and must be optional.", coded.GetProperty("message").GetString());
        // The refusal names the node by its id only; the finding adds where that node is in the Elsa 3 source.
        Assert.Equal("$.root.activities[0]", coded.GetProperty("path").GetString());

        var uncoded = Assert.Single(Errors(definitions["d-uncoded"]));
        Assert.Equal("ELS3-MIGRATION-COMPILE-REFUSED", uncoded.GetProperty("code").GetString());
        Assert.Equal("Workflow output 'Result' must target a declared workflow variable.", uncoded.GetProperty("message").GetString());
    }

    // A host that reads the exported workflows skips one that breaks a design rule, so the run may not call it published.
    [Fact]
    public async Task A_workflow_that_breaks_a_design_rule_is_reported_as_not_published()
    {
        using var host = new TestHostFolder();
        var export = Path.Combine(host.Root, "export");
        Directory.CreateDirectory(export);
        Write(export, Definition("invalid", WriteLine()));
        Write(export, Definition("blank-line", Activity("Write", "Elsa.WriteLine")));
        host.WriteLocalSettings("""
            { "CShells": { "Shells": { "default": { "Features": { "AcmeElsa3MigrationFixture": { "InvalidDefinition": "invalid" } } } } } }
            """);

        var (result, output) = await FixtureRun.RunAsync(host, MigrationCommand.Assess, export: export);

        Assert.Null(result.Refusal);
        using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "report.json")));
        var definitions = report.RootElement.GetProperty("definitions").EnumerateArray()
            .ToDictionary(definition => definition.GetProperty("definitionId").GetString()!, definition => definition);

        Assert.False(definitions["invalid"].GetProperty("published").GetBoolean());
        var error = Assert.Single(Errors(definitions["invalid"]));
        Assert.Equal(("Acme/Refused", "publish", "Workflow1:Write"), (error.GetProperty("code").GetString(), error.GetProperty("stage").GetString(), error.GetProperty("nodeId").GetString()));
        Assert.StartsWith("Acme refuses this text.", error.GetProperty("message").GetString(), StringComparison.Ordinal);

        // Elsa 3 wrote an empty line for a Write Line without text, and Elsa 4 does too.
        Assert.Empty(Errors(definitions["blank-line"]));
        Assert.True(definitions["blank-line"].GetProperty("published").GetBoolean());
    }

    // One rule for a target of this run that did not convert: a Bulk Dispatch Workflows of it is blocked by the target at
    // publication, as a Dispatch Workflow is, and is not told that the target is unknown.
    [Fact]
    public async Task A_bulk_dispatch_of_a_target_refused_for_its_own_finding_is_blocked_by_that_target()
    {
        using var host = new TestHostFolder();
        var export = Path.Combine(host.Root, "export");
        Directory.CreateDirectory(export);
        Write(export, Definition("b-bulk-caller", BulkDispatch("y-broken")));
        Write(export, Definition("y-broken", Activity("Unknown", "Acme.NotAnActivity")));

        var (result, output) = await FixtureRun.RunAsync(host, MigrationCommand.Assess, export: export);

        Assert.Null(result.Refusal);
        using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "report.json")));
        var definitions = report.RootElement.GetProperty("definitions").EnumerateArray()
            .ToDictionary(definition => definition.GetProperty("definitionId").GetString()!, definition => definition);

        var blocked = definitions["b-bulk-caller"];
        Assert.False(blocked.GetProperty("published").GetBoolean());
        Assert.Equal(["ELS3-MIGRATION-DISPATCH-TARGET-NOT-PUBLISHED"], ErrorCodes(blocked));
        Assert.Equal(["y-broken-v1"], blocked.GetProperty("blockedBy").EnumerateArray().Select(item => item.GetString()));
    }

    private static JsonObject BulkDispatch(string target)
    {
        var activity = Activity("Bulk", "Elsa.BulkDispatchWorkflows");
        activity["workflowDefinitionId"] = Literal("String", target);
        activity["items"] = new JsonObject
        {
            ["typeName"] = "Object",
            ["expression"] = new JsonObject { ["type"] = "JavaScript", ["value"] = "return [{ sku: 'A-1' }];" }
        };
        return activity;
    }

    private static IEnumerable<JsonElement> Errors(JsonElement definition) =>
        definition.GetProperty("findings").EnumerateArray().Where(finding => finding.GetProperty("severity").GetString() == "error");

    private static string[] ErrorCodes(JsonElement definition) =>
        Errors(definition).Select(finding => finding.GetProperty("code").GetString()!).Order(StringComparer.Ordinal).ToArray();

    private static void Write(string folder, JsonObject definition) =>
        File.WriteAllText(Path.Combine(folder, $"{definition["definitionId"]}.json"), definition.ToJsonString());

    private static JsonObject Definition(string id, JsonObject activity) => new()
    {
        ["id"] = $"{id}-v1",
        ["definitionId"] = id,
        ["name"] = id,
        ["description"] = Sentinel,
        ["createdAt"] = "2025-03-14T09:26:53.589+00:00",
        ["version"] = 1,
        ["toolVersion"] = "3.6.3.0",
        ["variables"] = new JsonArray(),
        ["inputs"] = new JsonArray(),
        ["outputs"] = new JsonArray(),
        ["outcomes"] = new JsonArray(),
        ["customProperties"] = new JsonObject(),
        ["isReadonly"] = false,
        ["isSystem"] = false,
        ["isLatest"] = true,
        ["isPublished"] = true,
        ["options"] = new JsonObject { ["usableAsActivity"] = false, ["autoUpdateConsumingWorkflows"] = false },
        ["root"] = new JsonObject
        {
            ["id"] = "Flowchart1",
            ["nodeId"] = "Workflow1:Flowchart1",
            ["name"] = "Flowchart1",
            ["type"] = "Elsa.Flowchart",
            ["version"] = 1,
            ["customProperties"] = new JsonObject { ["canStartWorkflow"] = false, ["runAsynchronously"] = false },
            ["activities"] = new JsonArray(activity),
            ["connections"] = new JsonArray(),
            ["variables"] = new JsonArray()
        }
    };

    private static JsonObject WriteLine()
    {
        var activity = Activity("Write", "Elsa.WriteLine");
        activity["text"] = Literal("String", $"{Sentinel}: text");
        return activity;
    }

    private static JsonObject Dispatch(string target)
    {
        var activity = Activity("Dispatch", "Elsa.DispatchWorkflow");
        activity["workflowDefinitionId"] = Literal("String", target);
        activity["waitForCompletion"] = Literal("Boolean", "false");
        return activity;
    }

    private static JsonObject Activity(string id, string type) => new()
    {
        ["id"] = id,
        ["nodeId"] = $"Workflow1:{id}",
        ["name"] = id,
        ["type"] = type,
        ["version"] = 1,
        ["customProperties"] = new JsonObject { ["canStartWorkflow"] = false, ["runAsynchronously"] = false }
    };

    private static JsonObject Literal(string typeName, string value) => new()
    {
        ["typeName"] = typeName,
        ["expression"] = new JsonObject { ["type"] = "Literal", ["value"] = value }
    };
}
