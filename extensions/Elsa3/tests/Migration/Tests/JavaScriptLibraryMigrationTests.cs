using System.Text.Json;
using Elsa3.Migration.Tests.Support;
using Elsa3.Migration.Tooling;

namespace Elsa3.Migration.Tests;

/// <summary>
/// Spec 1252 FR-024: a script calls a function the Elsa 3 host injected into every engine. Once the operator configures
/// that text as a JavaScript library of the migration host, under a namespace the operator chose, the report no longer
/// lists the function as missing.
/// </summary>
[Collection(nameof(CompositionCollection))]
public sealed class JavaScriptLibraryMigrationTests
{
    private const string FunctionMissing = "ELS3-JS-HOST-FUNCTION-MISSING";

    [Fact]
    public async Task A_library_configured_on_the_migration_host_removes_the_missing_function_finding()
    {
        using var host = new TestHostFolder();
        var export = Path.Combine(host.Root, "export");
        Directory.CreateDirectory(export);
        File.WriteAllText(Path.Combine(export, "orders.json"), Definition);

        var (before, beforeOutput) = await FixtureRun.RunAsync(host, MigrationCommand.Assess, export, output: Path.Combine(host.Root, "before"));
        host.WriteLocalSettings("""
            {
              "CShells": { "Shells": { "default": { "Features": { "JavaScriptJintEngine": { "Libraries": [
                { "Namespace": "acme", "Text": "function acmeValueAt(order, path) { return order[path]; } function validateAcmeOrder(order, results) { if (!acmeValueAt(order, 'id')) results.errors.push('id'); }" }
              ] } } } } }
            }
            """);
        var (after, afterOutput) = await FixtureRun.RunAsync(host, MigrationCommand.Assess, export, output: Path.Combine(host.Root, "after"));

        Assert.Null(before.Refusal);
        Assert.Null(after.Refusal);
        using var beforeReport = FixtureRun.ReadReport(beforeOutput);
        using var afterReport = FixtureRun.ReadReport(afterOutput);
        Assert.Contains((FunctionMissing, "validateAcmeOrder"), Findings(beforeReport));
        Assert.DoesNotContain(Findings(afterReport), finding => finding.Code == FunctionMissing);
        Assert.True(Orders(afterReport).GetProperty("published").GetBoolean(), Orders(afterReport).GetRawText());
    }

    private static JsonElement Orders(JsonDocument report) =>
        report.RootElement.GetProperty("definitions").EnumerateArray()
            .Single(definition => definition.GetProperty("definitionId").GetString() == "acme-orders");

    private static List<(string Code, string? ComponentName)> Findings(JsonDocument report) =>
        Orders(report).GetProperty("findings").EnumerateArray()
            .Select(finding => (finding.GetProperty("code").GetString()!,
                finding.TryGetProperty("componentName", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null))
            .ToList();

    private const string Definition = """
        {
          "id": "acme-orders-v1",
          "definitionId": "acme-orders",
          "name": "AcmeOrders",
          "version": 1,
          "toolVersion": "3.6.3.0",
          "variables": [],
          "inputs": [],
          "outputs": [],
          "outcomes": [],
          "customProperties": {},
          "isLatest": true,
          "isPublished": true,
          "options": { "usableAsActivity": false, "autoUpdateConsumingWorkflows": false },
          "root": {
            "id": "Flowchart1", "nodeId": "Workflow1:Flowchart1", "name": "Flowchart1", "type": "Elsa.Flowchart", "version": 1,
            "activities": [
              {
                "id": "Script", "nodeId": "Workflow1:Script", "name": "Script", "type": "Elsa.RunJavaScript", "version": 1,
                "script": { "typeName": "String", "expression": { "type": "Literal", "value": "const results = { errors: [] }; validateAcmeOrder({ total: 5 }, results); return results.errors.length;" } }
              }
            ],
            "connections": [],
            "variables": []
          }
        }
        """;
}
