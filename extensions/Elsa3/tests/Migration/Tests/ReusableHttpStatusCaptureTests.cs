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

    // A capture into a variable of another type is not converted: Elsa 3 converted the value when it stored it, and
    // which conversion that was is not the converter's to choose. The reusable is refused at the step, by the graph
    // provider's own diagnostic, with the change to make in Elsa 3.
    [Fact]
    public async Task A_reusable_that_captures_a_script_result_into_a_String_variable_is_refused_at_the_step()
    {
        var definition = await AcmeAssessment.AssessAsync(
            """{ "id": "Script", "nodeId": "Workflow1:Script", "name": "Script", "type": "Elsa.RunJavaScript", "version": 1, "script": { "typeName": "String", "expression": { "type": "Literal", "value": "return 'acme';" } }, "result": { "typeName": "Object", "memoryReference": { "id": "r1" } } }""",
            AcmeAssessment.Variable("r1", "Result", "String"), reusable: true);

        Assert.False(AcmeAssessment.Published(definition));
        var finding = Assert.Single(AcmeAssessment.Errors(definition));
        Assert.Equal("activity.graph.body-capture-type-incompatible", AcmeAssessment.Text(finding, "code"));
        Assert.Equal("publish", AcmeAssessment.Text(finding, "stage"));
        Assert.Equal("Workflow1:Script", AcmeAssessment.Text(finding, "nodeId"));
        Assert.Equal("$.root.activities[0]", AcmeAssessment.Text(finding, "path"));
        Assert.Contains("cannot be captured into graph variable 'Result' of type 'String'", AcmeAssessment.Text(finding, "message"), StringComparison.Ordinal);
        Assert.Contains("change the type of the variable that captures the output to the output's type (the message gives both types) or to Object",
            AcmeAssessment.Text(finding, "guidance"), StringComparison.Ordinal);
        Assert.DoesNotContain(definition.GetProperty("findings").EnumerateArray(),
            other => AcmeAssessment.Text(other, "message") == "The activity provider reported an issue.");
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
