using Elsa3.Migration.Tests.Support;
using static Elsa3.Migration.Tests.Support.AcmeAssessment;

namespace Elsa3.Migration.Tests;

/// <summary>
/// A Send HTTP Request port that holds an empty container runs nothing in Elsa 3 (the container completes at once, as
/// an unset port does), so it converts as an unset port. A port that holds activities is refused, with what to change
/// in Elsa 3.
/// </summary>
[Collection(nameof(CompositionCollection))]
public sealed class SendHttpRequestPortTests
{
    [Theory]
    [InlineData("Elsa.Flowchart", """ "activities": [], "connections": [], "variables": [] """)]
    [InlineData("Elsa.Flowchart", """ "variables": [] """)]
    [InlineData("Elsa.Sequence", """ "activities": [], "variables": [] """)]
    public async Task A_port_that_holds_an_empty_container_publishes(string containerType, string containerMembers)
    {
        var definition = await AssessAsync(SendHttpRequest("Elsa.SendHttpRequest", Port(containerType, containerMembers)));

        Assert.True(Published(definition), definition.GetRawText());
        Assert.Empty(Errors(definition));
    }

    [Fact]
    public async Task A_port_that_holds_activities_is_refused_with_what_to_change_in_Elsa_3()
    {
        var definition = await AssessAsync(SendHttpRequest("Elsa.SendHttpRequest", Port("Elsa.Flowchart", """
            "activities": [{ "id": "Log", "nodeId": "Workflow1:Send:Flowchart2:Log", "name": "Log", "type": "Elsa.WriteLine", "version": 1,
              "text": { "typeName": "String", "expression": { "type": "Literal", "value": "unexpected status" } } }],
            "connections": [], "variables": []
            """)));

        Assert.False(Published(definition));
        var finding = Assert.Single(Errors(definition), error => Text(error, "code") == "ELS3-ACTIVITY-NO-COUNTERPART");
        Assert.Equal("Port 'unmatchedStatusCode' holds an activity, which Elsa 3 ran inside this activity. The Elsa 4 activity cannot hold activities.", Text(finding, "message"));
        var guidance = Text(finding, "guidance");
        Assert.StartsWith("Elsa 3 ran the activities a port holds when the response matched that port", guidance, StringComparison.Ordinal);
        Assert.Contains("In Elsa 3, inside a Flowchart, replace this activity with Flow Send HTTP Request", guidance, StringComparison.Ordinal);
        Assert.Contains("Before: Send HTTP Request, with 'Notify Acme' inside its port for status 404. After: Flow Send HTTP Request, outcome '404' connected to 'Notify Acme'.", guidance, StringComparison.Ordinal);
        Assert.Contains("empty the port in Elsa 3 instead: an empty port converts", guidance, StringComparison.Ordinal);
    }

    private static string Port(string containerType, string containerMembers) =>
        $$""" "unmatchedStatusCode": { "id": "Flowchart2", "nodeId": "Workflow1:Send:Flowchart2", "name": "Flowchart2", "type": "{{containerType}}", "version": 1, {{containerMembers}} } """;
}
