using Elsa3.Migration.Tests.Support;
using static Elsa3.Migration.Tests.Support.AcmeAssessment;

namespace Elsa3.Migration.Tests;

/// <summary>
/// A Set Variable activity that writes a typed variable from an expression. Elsa 3 converted what the expression gave
/// to the variable's type when it stored it; which conversion that was is not the converter's to choose, so the
/// activity is refused at conversion, located, with the change to make in Elsa 3. Where nothing has to be converted
/// (an Object variable, a Liquid template into a String variable) the activity converts.
/// </summary>
[Collection(nameof(CompositionCollection))]
public sealed class SetVariableTypedTargetTests
{
    private static string Variables(string claimType) =>
        string.Join(",", Variable("t1", "Tokens", "Object"), Variable("c1", "ClaimType", "String"), Variable("v1", "Claim", claimType));

    [Theory]
    [InlineData("String", "return getTokens()[getClaimType()];")]
    [InlineData("String", "return 'acme';")]
    [InlineData("Int32", "return getTokens().length;")]
    [InlineData("Boolean", "return getTokens()[getClaimType()] != null;")]
    public async Task A_typed_variable_set_from_a_script_is_refused_at_the_activity_with_the_change_to_make_in_Elsa_3(string variableType, string script)
    {
        var definition = await AssessAsync(SetVariable(variableType, script), Variables(variableType));

        Assert.False(Published(definition));
        var finding = Assert.Single(Errors(definition));
        Assert.Equal("ELS3-SET-VARIABLE-TYPED-FROM-EXPRESSION", Text(finding, "code"));
        Assert.Equal("conversion", Text(finding, "stage"));
        Assert.Equal("Workflow1:Set", Text(finding, "nodeId"));
        Assert.Equal("$.root.activities[0].value", Text(finding, "path"));
        Assert.Equal(
            $"Set Variable writes variable 'Claim' of type {variableType} from a JavaScript expression. Elsa 3 converted whatever the expression gave to {variableType} when it stored it. " +
            $"Elsa 4 does not convert on a write: a {variableType} variable is set only from an expression that declares {variableType}, and an Elsa 3 expression declares no type.",
            Text(finding, "message"));
        var guidance = Text(finding, "guidance");
        Assert.StartsWith($"In Elsa 3, change the type of variable 'Claim' from {variableType} to Object and run the migration again", guidance, StringComparison.Ordinal);
        Assert.Contains("Before: variable 'AcmeTotal' of type String, set from 'return acmeOrder.total;'", guidance, StringComparison.Ordinal);
        Assert.Contains("After: variable 'AcmeTotal' of type Object, set from the same script", guidance, StringComparison.Ordinal);
        // The count is the number of checks listed: the default-value check is the third, and a String variable has none.
        var third = guidance.Contains(" Third, the default value", StringComparison.Ordinal);
        Assert.Equal(!StringComparer.OrdinalIgnoreCase.Equals(variableType, "String"), third);
        Assert.Contains(third ? "Check three things" : "Check two things", guidance, StringComparison.Ordinal);
        if (third)
            Assert.Contains("place it before the workflow's first activity, or directly after the trigger when the workflow starts with one", guidance, StringComparison.Ordinal);
        Assert.Contains("Second, every reader of 'Claim'", guidance, StringComparison.Ordinal);
    }

    // The guidance holds: the change it names converts.
    [Fact]
    public async Task The_same_script_into_an_Object_variable_publishes()
    {
        var definition = await AssessAsync(SetVariable("Object", "return getTokens()[getClaimType()];"), Variables("Object"));

        Assert.True(Published(definition), definition.GetRawText());
        Assert.Empty(Errors(definition));
    }

    // A template always gives text, so a String variable needs no conversion.
    [Fact]
    public async Task A_String_variable_set_from_a_Liquid_template_publishes()
    {
        var set = """{ "id": "Set", "nodeId": "Workflow1:Set", "name": "Set", "type": "Elsa.SetVariable", "version": 1, "variable": { "id": "v1", "name": "Claim", "typeName": "String" }, "value": { "typeName": "Object", "expression": { "type": "Liquid", "value": "claim {{ Variables.ClaimType }}" } } }""";

        var definition = await AssessAsync(set, Variables("String"), localSettings: """
            { "CShells": { "Shells": { "default": { "Features": { "Liquid": {} } } } } }
            """);

        Assert.True(Published(definition), definition.GetRawText());
        Assert.Empty(Errors(definition));
    }
}
