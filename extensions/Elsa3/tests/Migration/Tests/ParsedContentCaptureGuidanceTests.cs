using Elsa3.Migration.Tests.Support;
using static Elsa3.Migration.Tests.Support.AcmeAssessment;

namespace Elsa3.Migration.Tests;

/// <summary>
/// A ParsedContent capture the converter refuses (spec 1250: an Object and a String capture convert) says what to change in
/// the Elsa 3 workflow, never what to edit after conversion: the next migration run overwrites the converted workflow.
/// </summary>
[Collection(nameof(CompositionCollection))]
public sealed class ParsedContentCaptureGuidanceTests
{
    private const string Capture = """ "parsedContent": { "typeName": "Object", "memoryReference": { "id": "b1" } } """;

    [Theory]
    [InlineData("JSON")]
    public async Task A_refused_ParsedContent_capture_names_the_change_in_the_Elsa_3_workflow(string variableType)
    {
        var definition = await AssessAsync(SendHttpRequest("Elsa.FlowSendHttpRequest", Capture), Variable("b1", "Body", variableType));

        Assert.False(Published(definition));
        var finding = Assert.Single(Errors(definition));
        Assert.Equal("ELS3-ACTIVITY-MEMBER-SEMANTICS-CHANGED", Text(finding, "code"));
        Assert.Equal("$.root.activities[0].parsedContent", Text(finding, "path"));
        Assert.Contains($"n Elsa 3, change the type of variable 'Body' from {variableType} to Object and run the migration again", Text(finding, "guidance"), StringComparison.Ordinal);
        Assert.Contains("Before: variable 'AcmeOrderResponse' of type AcmeOrder captures ParsedContent", Text(finding, "guidance"), StringComparison.Ordinal);
        Assert.Contains("Second, what the endpoint answers: this change is right only when it always answers with JSON.", Text(finding, "guidance"), StringComparison.Ordinal);
        // What Elsa 3 stored for a body that is not JSON, and what Elsa 4 does with it.
        Assert.Contains("In Elsa 3 the output was null for an empty body, the text for a text/plain or text/html answer and a file for any other content type that is not JSON or XML, and the variable was given that value; for an XML answer it tried to read the XML as the variable's type and gave no text; " +
                            "in Elsa 4 the capture reads the body as JSON, and an empty body or one that is not JSON fails the activity.", Text(finding, "guidance"), StringComparison.Ordinal);
        Assert.DoesNotContain("after conversion", Text(finding, "guidance"), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("after import", Text(finding, "guidance"), StringComparison.OrdinalIgnoreCase);
    }

    // Decided 2026-12-07: a String capture converts as the body as text. The finding is one to reconsider, at the
    // capture, and the workflow publishes with no change in Elsa 3.
    [Fact(Skip = "#6664: the kernel host refuses the converted Send HTTP Request's 'ResponseBody' capture ('On this host the response body is parsed, so it reads differently'), so the workflow does not publish.")]
    public async Task A_ParsedContent_capture_into_a_String_variable_publishes_with_a_finding_to_reconsider()
    {
        var definition = await AssessAsync(SendHttpRequest("Elsa.FlowSendHttpRequest", Capture), Variable("b1", "Body", "String"));

        Assert.True(Published(definition), definition.GetRawText());
        Assert.Empty(Errors(definition));
        var finding = Assert.Single(definition.GetProperty("findings").EnumerateArray(), finding => Text(finding, "code") == "ELS3-BEHAVIOUR-HTTP-PARSED-CONTENT-TEXT");
        Assert.Equal("reconsider", Text(finding, "category"));
        Assert.Equal("$.root.activities[0].parsedContent", Text(finding, "path"));
        Assert.Contains("is captured into String variable 'Body' as the response body as text", Text(finding, "message"), StringComparison.Ordinal);
        Assert.Contains("(a) An empty body: Elsa 3 stored null, Elsa 4 stores an empty text ('').", Text(finding, "message"), StringComparison.Ordinal);
        Assert.Contains("Otherwise check every reader of 'Body', and make the change in the Elsa 3 workflow", Text(finding, "guidance"), StringComparison.Ordinal);
        Assert.DoesNotContain("after conversion", Text(finding, "guidance"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact(Skip = "#6664: the kernel host refuses the converted Send HTTP Request's 'ResponseBody' capture ('This host applies no Profile conversion; only identity and numeric widening'), so the workflow does not publish.")]
    public async Task A_ParsedContent_capture_into_an_Object_variable_publishes()
    {
        var definition = await AssessAsync(SendHttpRequest("Elsa.FlowSendHttpRequest", Capture), Variable("b1", "Body", "Object"));

        Assert.True(Published(definition), definition.GetRawText());
    }
}
