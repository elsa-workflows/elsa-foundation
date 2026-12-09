using Elsa3.Migration.Tests.Support;
using static Elsa3.Migration.Tests.Support.AcmeAssessment;

namespace Elsa3.Migration.Tests;

/// <summary>
/// An output captured into a variable. Elsa 3 converted the value to the variable's type only when it loaded the
/// workflow again; which form a reader needs is not the converter's to choose, so a capture into a variable of another type is refused at
/// conversion, at the step, in a standalone workflow and in a reusable one alike, with the change to make in Elsa 3.
/// Where nothing is converted (the same type, an Object variable, a status code into Int32) the capture converts.
/// </summary>
[Collection(nameof(CompositionCollection))]
public sealed class OutputCaptureTypeTests
{
    private static string Script(string variableId) =>
        $$"""{ "id": "Script", "nodeId": "Workflow1:Script", "name": "Script", "type": "Elsa.RunJavaScript", "version": 1, "script": { "typeName": "String", "expression": { "type": "Literal", "value": "return 12.5;" } }, "result": { "typeName": "Object", "memoryReference": { "id": "{{variableId}}" } } }""";

    private static string StatusCapture(string type) => $$""" "statusCode": { "typeName": "{{type}}", "memoryReference": { "id": "s1" } } """;

    [Theory]
    [InlineData(false, "String")]
    [InlineData(true, "String")]
    [InlineData(false, "Int32")]
    [InlineData(false, "Boolean")]
    public async Task A_script_result_captured_into_a_typed_variable_is_refused_at_the_step(bool reusable, string variableType)
    {
        var definition = await AssessAsync(Script("r1"), Variable("r1", "Result", variableType), reusable);

        Assert.False(Published(definition));
        var finding = Assert.Single(Errors(definition));
        Assert.Equal("ELS3-CAPTURE-INTO-ANOTHER-TYPE", Text(finding, "code"));
        Assert.Equal("conversion", Text(finding, "stage"));
        Assert.Equal("Workflow1:Script", Text(finding, "nodeId"));
        Assert.Equal("$.root.activities[0].result.memoryReference", Text(finding, "path"));
        Assert.Equal(
            $"Output 'result' of type Object is captured into variable 'Result' of type {variableType}. Elsa 3 stored the value as the activity gave it and converted it to {variableType} only later: when the workflow was loaded again after it had suspended, or once a JavaScript expression that uses 'variables.Result' had run. So a reader got one form or the other. " +
            "Elsa 4 does not convert on a capture: an output is stored in a variable of its own type or of type Object.",
            Text(finding, "message"));
        var guidance = Text(finding, "guidance");
        Assert.StartsWith($"In Elsa 3, change the type of variable 'Result' from {variableType} to Object and run the migration again", guidance, StringComparison.Ordinal);
        Assert.Contains("Before: variable 'AcmeResult' of type String captures the result of a Run JavaScript activity", guidance, StringComparison.Ordinal);
        Assert.Contains("After: variable 'AcmeResult' of type Object captures the same result", guidance, StringComparison.Ordinal);
        // The count is the number of checks listed: the default-value check is the third, and a String variable has none.
        var third = guidance.Contains(" Third, the default value", StringComparison.Ordinal);
        Assert.Equal(!StringComparer.OrdinalIgnoreCase.Equals(variableType, "String"), third);
        Assert.Contains(third ? "Check three things" : "Check two things", guidance, StringComparison.Ordinal);
        if (third)
            Assert.Contains("place it before the workflow's first activity, or directly after the trigger when the workflow starts with one", guidance, StringComparison.Ordinal);
        Assert.Contains("Second, every reader of 'Result'", guidance, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Elsa.SendHttpRequest", false)]
    [InlineData("Elsa.FlowSendHttpRequest", true)]
    public async Task A_status_code_captured_into_a_String_variable_is_refused_with_the_outputs_type_named(string activityType, bool reusable)
    {
        var definition = await AssessAsync(SendHttpRequest(activityType, StatusCapture("String")), Variable("s1", "Status", "String"), reusable);

        Assert.False(Published(definition));
        var finding = Assert.Single(Errors(definition));
        Assert.Equal("ELS3-CAPTURE-INTO-ANOTHER-TYPE", Text(finding, "code"));
        Assert.Equal("Workflow1:Send", Text(finding, "nodeId"));
        Assert.StartsWith("In Elsa 3, change the type of variable 'Status' from String to Int32 (the output's type) or to Object", Text(finding, "guidance"), StringComparison.Ordinal);
    }

    // The safe shapes: nothing is converted, so they convert as before.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_script_result_captured_into_an_Object_variable_publishes(bool reusable)
    {
        var definition = await AssessAsync(Script("r1"), Variable("r1", "Result", "Object"), reusable);

        Assert.True(Published(definition), definition.GetRawText());
        Assert.Empty(Errors(definition));
    }

    [Theory]
    [InlineData("Elsa.SendHttpRequest", false, "Int32")]
    [InlineData("Elsa.FlowSendHttpRequest", false, "Int32")]
    [InlineData("Elsa.SendHttpRequest", true, "Int32")]
    [InlineData("Elsa.FlowSendHttpRequest", false, "Object")]
    public async Task A_status_code_captured_into_an_Int32_or_Object_variable_publishes(string activityType, bool reusable, string variableType)
    {
        var definition = await AssessAsync(SendHttpRequest(activityType, StatusCapture(variableType)), Variable("s1", "Status", variableType), reusable);

        Assert.True(Published(definition), definition.GetRawText());
        Assert.Empty(Errors(definition));
    }
}
