using static Elsa3.Migration.Tests.Support.AcmeAssessment;

namespace Elsa3.Migration.Tests;

/// <summary>
/// A definition as Elsa 3.0 exported it: flat connections (activity ids as text, the ports beside them), no node ids, a
/// <c>start</c> member and <c>applicationProperties</c> on the flowchart. Elsa 3.6.3 still reads and runs it, so it
/// converts like the same workflow in the current form.
/// </summary>
[Collection(nameof(CompositionCollection))]
public sealed class OlderExportFormTests
{
    [Fact]
    public async Task A_definition_in_the_older_export_form_converts_and_publishes()
    {
        var definition = await AssessDefinitionAsync($$"""
            {
              "id": "acme-orders-v1", "definitionId": "acme-orders", "name": "AcmeOrders", "description": "", "createdAt": "2024-01-01T00:00:00+00:00", "version": 1,
              "variables": [{{Variable("v1", "Claim", "Object")}}], "inputs": [], "outputs": [], "outcomes": [], "customProperties": {}, "isReadonly": false, "isLatest": true, "isPublished": true,
              "options": { "usableAsActivity": false, "autoUpdateConsumingWorkflows": false },
              "root": { "type": "Elsa.Flowchart", "version": 1, "id": "Flowchart1", "metadata": { "displayText": "Flowchart" },
                "applicationProperties": { "NotFoundConnectionsKey": [], "canStartWorkflow": false, "runAsynchronously": false },
                "start": "First",
                "activities": [{{Set("First")}}, {{Set("Second")}}],
                "connections": [{ "source": "First", "target": "Second", "sourcePort": "Done", "targetPort": "In" }] },
              "toolVersion": "3.0.0.0"
            }
            """);

        Assert.True(Published(definition), definition.GetRawText());
        Assert.Empty(Errors(definition));
    }

    private static string Set(string id) =>
        $$"""{ "variable": { "id": "v1", "name": "Claim", "typeName": "Object" }, "value": { "typeName": "Object", "expression": { "type": "Literal", "value": "acme" } }, "id": "{{id}}", "type": "Elsa.SetVariable", "version": 1, "customProperties": { "canStartWorkflow": false, "runAsynchronously": false }, "metadata": { "designer": { "position": { "x": 0, "y": 0 } } }, "name": "{{id}}" }""";
}
