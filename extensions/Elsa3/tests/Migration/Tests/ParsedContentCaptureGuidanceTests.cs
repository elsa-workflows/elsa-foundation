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
        Assert.StartsWith("In the Elsa 3 workflow, change variable 'Body' to type Object and run the migration again", Text(finding, "guidance"), StringComparison.Ordinal);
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
