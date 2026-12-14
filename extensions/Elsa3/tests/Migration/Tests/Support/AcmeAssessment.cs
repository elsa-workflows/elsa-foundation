using System.Text.Json;
using Elsa3.Migration.Tooling;

namespace Elsa3.Migration.Tests.Support;

/// <summary>
/// Runs <c>assess</c> end to end over one generic definition: a flowchart with one activity, the way an Elsa 3 export
/// writes it. Tests that only differ in that activity and the workflow's variables share this.
/// </summary>
internal static class AcmeAssessment
{
    /// <summary>The definition's entry in the report, cloned so it outlives the report document.</summary>
    public static async Task<JsonElement> AssessAsync(string activity, string variables = "", bool reusable = false, string? localSettings = null)
    {
        return await AssessDefinitionAsync($$"""
            {
              "id": "acme-orders-v1", "definitionId": "acme-orders", "name": "AcmeOrders", "version": 1, "toolVersion": "3.6.3.0",
              "variables": [{{variables}}], "inputs": [], "outputs": [], "outcomes": [], "customProperties": {}, "isLatest": true, "isPublished": true,
              "options": { "usableAsActivity": {{(reusable ? "true" : "false")}}, "autoUpdateConsumingWorkflows": false },
              "root": { "id": "Flowchart1", "nodeId": "Workflow1:Flowchart1", "name": "Flowchart1", "type": "Elsa.Flowchart", "version": 1,
                "activities": [{{activity}}], "connections": [], "variables": [] }
            }
            """, localSettings);
    }

    /// <summary>The same over a whole definition, for a test that needs more than one activity or another root.</summary>
    public static async Task<JsonElement> AssessDefinitionAsync(string definition, string? localSettings = null)
    {
        using var host = new TestHostFolder();
        if (localSettings is not null)
            host.WriteLocalSettings(localSettings);

        var export = Path.Combine(host.Root, "export");
        Directory.CreateDirectory(export);
        File.WriteAllText(Path.Combine(export, "acme-orders.json"), definition);
        var (result, output) = await FixtureRun.RunAsync(host, MigrationCommand.Assess, export);
        Assert.Null(result.Refusal);
        using var report = FixtureRun.ReadReport(output);
        return Assert.Single(report.RootElement.GetProperty("definitions").EnumerateArray()).Clone();
    }

    public static bool Published(JsonElement definition) => definition.GetProperty("published").GetBoolean();

    public static JsonElement[] Errors(JsonElement definition) =>
        definition.GetProperty("findings").EnumerateArray().Where(finding => finding.GetProperty("severity").GetString() == "error").ToArray();

    public static string Text(JsonElement finding, string member) => finding.GetProperty(member).GetString()!;

    /// <summary>A workflow variable as an Elsa 3 export declares it.</summary>
    public static string Variable(string id, string name, string type) =>
        $$"""{ "id": "{{id}}", "name": "{{name}}", "typeName": "{{type}}", "isArray": false, "storageDriverTypeName": "Elsa.Workflows.WorkflowInstanceStorageDriver, Elsa.Workflows.Core" }""";

    /// <summary>A Set Variable activity that writes variable <c>v1</c> (named <c>Claim</c>) from a JavaScript value.</summary>
    public static string SetVariable(string variableType, string script) =>
        $$"""{ "id": "Set", "nodeId": "Workflow1:Set", "name": "Set", "type": "Elsa.SetVariable", "version": 1, "variable": { "id": "v1", "name": "Claim", "typeName": "{{variableType}}" }, "value": { "typeName": "Object", "expression": { "type": "JavaScript", "value": "{{script}}" } } }""";

    /// <summary>A Send HTTP Request activity (either variant) with extra members, such as a port or a capture.</summary>
    public static string SendHttpRequest(string type, string members) =>
        $$"""{ "id": "Send", "nodeId": "Workflow1:Send", "name": "Send", "type": "{{type}}", "version": 1, "expectedStatusCodes": {{(type == "Elsa.SendHttpRequest" ? """[{ "statusCode": 200 }]""" : """{ "typeName": "Int32[]", "expression": { "type": "Literal", "value": [200] } }""")}}, "url": { "typeName": "System.Uri, System.Private.Uri", "expression": { "type": "Literal", "value": "https://acme.example/orders" } }, "method": { "typeName": "String", "expression": { "type": "Literal", "value": "GET" } }, {{members}} }""";
}
