using Elsa3.Migration.Tests.Support;
using static Elsa3.Migration.Tests.Support.AcmeAssessment;

namespace Elsa3.Migration.Tests;

/// <summary>
/// A ParsedContent capture the converter refuses (spec 1250: only an Object capture converts) says what to change in
/// the Elsa 3 workflow, never what to edit after conversion: the next migration run overwrites the converted workflow.
/// </summary>
[Collection(nameof(CompositionCollection))]
public sealed class ParsedContentCaptureGuidanceTests
{
    private const string Capture = """ "parsedContent": { "typeName": "Object", "memoryReference": { "id": "b1" } } """;

    [Theory]
    [InlineData("String")]
    [InlineData("JSON")]
    public async Task A_refused_ParsedContent_capture_names_the_change_in_the_Elsa_3_workflow(string variableType)
    {
        var definition = await AssessAsync(SendHttpRequest("Elsa.FlowSendHttpRequest", Capture), Variable("b1", "Body", variableType));

        Assert.False(Published(definition));
        var finding = Assert.Single(Errors(definition));
        Assert.Equal("ELS3-ACTIVITY-MEMBER-SEMANTICS-CHANGED", Text(finding, "code"));
        Assert.Equal("$.root.activities[0].parsedContent", Text(finding, "path"));
        Assert.Contains($"n Elsa 3, change the type of variable 'Body' from {variableType} to Object and run the migration again", Text(finding, "guidance"), StringComparison.Ordinal);
        Assert.Contains("Before: variable 'AcmeBody' of type String captures ParsedContent", Text(finding, "guidance"), StringComparison.Ordinal);
        // A String variable also gets the XML and text case, for which no change in Elsa 3 converts the capture.
        Assert.Contains(
            variableType == "String"
                ? "(2) It answers with XML or plain text (a SOAP service, for example), or can answer with an empty body: do not change the variable to Object"
                : "Second, what the endpoint answers: this change is right only when it always answers with JSON.",
            Text(finding, "guidance"), StringComparison.Ordinal);
        // A variable of another type: what Elsa 3 stored for a body that is not JSON, and what Elsa 4 does with it.
        if (variableType != "String")
            Assert.Contains("In Elsa 3 the output was null for an empty body, the text for a text/plain or text/html answer and a file for any other content type that is not JSON or XML, and the variable was given that value; for an XML answer it tried to read the XML as the variable's type and gave no text; " +
                            "in Elsa 4 the capture reads the body as JSON, and an empty body or one that is not JSON fails the activity.", Text(finding, "guidance"), StringComparison.Ordinal);
        Assert.DoesNotContain("after conversion", Text(finding, "guidance"), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("after import", Text(finding, "guidance"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_ParsedContent_capture_into_an_Object_variable_publishes()
    {
        var definition = await AssessAsync(SendHttpRequest("Elsa.FlowSendHttpRequest", Capture), Variable("b1", "Body", "Object"));

        Assert.True(Published(definition), definition.GetRawText());
    }
}
