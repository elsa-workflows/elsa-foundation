using System.Text.Json;
using Elsa3.Migration.Tests.Support;
using Elsa3.Migration.Tooling;

namespace Elsa3.Migration.Tests;

/// <summary>
/// A reusable workflow whose Send HTTP Request captures StatusCode into an Int32 variable publishes: that is how an
/// Elsa 3 author keeps the status code. Elsa 4 declares the output as a number that can be absent (<c>Int32?</c>), which
/// is the same type for a capture.
/// </summary>
[Collection(nameof(CompositionCollection))]
public sealed class ReusableHttpStatusCaptureTests
{
    [Theory]
    [InlineData("Elsa.SendHttpRequest", """[{ "statusCode": 200 }]""")]
    [InlineData("Elsa.FlowSendHttpRequest", """{ "typeName": "Int32[]", "expression": { "type": "Literal", "value": [200] } }""")]
    public async Task A_reusable_that_captures_the_status_code_into_an_Int32_variable_publishes(string activityType, string expectedStatusCodes)
    {
        using var host = new TestHostFolder();
        var export = Path.Combine(host.Root, "export");
        Directory.CreateDirectory(export);
        File.WriteAllText(Path.Combine(export, "notifier.json"), Definition(activityType, expectedStatusCodes));
        var (result, output) = await FixtureRun.RunAsync(host, MigrationCommand.Assess, export);
        Assert.Null(result.Refusal);
        using var report = FixtureRun.ReadReport(output);

        var definition = Assert.Single(report.RootElement.GetProperty("definitions").EnumerateArray());
        Assert.True(definition.GetProperty("published").GetBoolean(), definition.GetRawText());
    }

    // Every capture in a reusable body converts as a workflow's capture does: the value is converted to the variable's
    // type when it is stored. Here a script result (declared Object in Elsa 3) goes into a String variable.
    [Fact]
    public async Task A_reusable_that_captures_a_script_result_into_a_String_variable_publishes()
    {
        var definition = await AcmeAssessment.AssessAsync(
            """{ "id": "Script", "nodeId": "Workflow1:Script", "name": "Script", "type": "Elsa.RunJavaScript", "version": 1, "script": { "typeName": "String", "expression": { "type": "Literal", "value": "return 'acme';" } }, "result": { "typeName": "Object", "memoryReference": { "id": "r1" } } }""",
            AcmeAssessment.Variable("r1", "Result", "String"), reusable: true);

        Assert.True(AcmeAssessment.Published(definition), definition.GetRawText());
    }

    private static string Definition(string activityType, string expectedStatusCodes) => $$"""
        {
          "id": "acme-notifier-v1",
          "definitionId": "acme-notifier",
          "name": "AcmeNotifier",
          "version": 1,
          "toolVersion": "3.6.3.0",
          "variables": [
            { "id": "status1", "name": "StatusCode", "typeName": "Int32", "isArray": false,
              "storageDriverTypeName": "Elsa.Workflows.WorkflowInstanceStorageDriver, Elsa.Workflows.Core" }
          ],
          "inputs": [],
          "outputs": [],
          "outcomes": [],
          "customProperties": {},
          "isLatest": true,
          "isPublished": true,
          "options": { "usableAsActivity": true, "autoUpdateConsumingWorkflows": false },
          "root": {
            "id": "Flowchart1", "nodeId": "Workflow1:Flowchart1", "name": "Flowchart1", "type": "Elsa.Flowchart", "version": 1,
            "activities": [
              {
                "id": "Send", "nodeId": "Workflow1:Send", "name": "Send", "type": "{{activityType}}", "version": 1,
                "expectedStatusCodes": {{expectedStatusCodes}},
                "url": { "typeName": "System.Uri, System.Private.Uri", "expression": { "type": "Literal", "value": "https://acme.example/notify" } },
                "method": { "typeName": "String", "expression": { "type": "Literal", "value": "GET" } },
                "statusCode": { "typeName": "Int32", "memoryReference": { "id": "status1" } }
              }
            ],
            "connections": [],
            "variables": []
          }
        }
        """;
}
