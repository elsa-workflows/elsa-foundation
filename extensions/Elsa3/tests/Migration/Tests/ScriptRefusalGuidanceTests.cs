using Elsa3.Migration.Tests.Support;
using static Elsa3.Migration.Tests.Support.AcmeAssessment;

namespace Elsa3.Migration.Tests;

/// <summary>
/// A refused script says what is wrong with it and what to change in the Elsa 3 workflow: a script that can end without
/// a value, a name nothing declares, and JavaScript that does not parse.
/// </summary>
[Collection(nameof(CompositionCollection))]
public sealed class ScriptRefusalGuidanceTests
{
    private static readonly string Claim = Variable("v1", "Claim", "Object");

    [Fact]
    public async Task A_script_that_can_end_without_a_value_is_told_to_return_one()
    {
        var definition = await AssessAsync(SetVariable("Object", "const claim = getClaim(); if (claim) { return claim.name }"), Claim);

        Assert.False(Published(definition));
        var finding = Assert.Single(Errors(definition));
        Assert.Equal("VF-IMP-006", Text(finding, "code"));
        Assert.Equal("Workflow1:Set", Text(finding, "nodeId"));
        Assert.Contains("can finish without returning", Text(finding, "message"), StringComparison.Ordinal);
        Assert.Equal(
            "In Elsa 3, end the script with the value it should give: add a final 'return <value>;' after the last statement, or make every branch of the last if/else return a value.",
            Text(finding, "guidance"));
    }

    [Fact]
    public async Task A_misspelled_variable_is_reported_as_undeclared_with_the_name_the_script_declares()
    {
        var definition = await AssessAsync(SetVariable("Object", "var validationErrors = getClaim(); return { message: validationerrors };"), Claim);

        Assert.False(Published(definition));
        var finding = Assert.Single(Errors(definition));
        Assert.Equal("ELS3-JS-HOST-FUNCTION-MISSING", Text(finding, "code"));
        Assert.Equal(
            "JavaScript uses 'validationerrors', which nothing declares: the script has no variable, parameter or function of that name, and neither Elsa 4 nor a registered host function provides one.",
            Text(finding, "message"));
        Assert.StartsWith(
            "The script declares 'validationErrors': if that is the name meant, correct the spelling in the Elsa 3 workflow. If a text value was meant, put it in quotes ('validationerrors'). Only if 'validationerrors' is a custom global of the Elsa 3 host: ",
            Text(finding, "guidance"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_undeclared_name_without_a_near_match_is_told_to_check_the_spelling_or_quote_it()
    {
        var definition = await AssessAsync(SetVariable("Object", "var items = [getClaim()]; return items.filter(e => error in e);"), Claim);

        var finding = Assert.Single(Errors(definition));
        Assert.Equal("ELS3-JS-HOST-FUNCTION-MISSING", Text(finding, "code"));
        Assert.StartsWith(
            "In the Elsa 3 workflow, check the spelling of the name against the script's own variables. If a text value was meant, put it in quotes ('error'). Only if 'error' is a custom global of the Elsa 3 host: ",
            Text(finding, "guidance"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task JavaScript_that_does_not_parse_is_reported_with_the_parsers_message_and_position()
    {
        var definition = await AssessAsync(SetVariable("Object", "return { a: { b: 'x' + getClaim(); } }"), Claim);

        Assert.False(Published(definition));
        var finding = Assert.Single(Errors(definition));
        Assert.Equal("VF-IMP-007", Text(finding, "code"));
        Assert.Equal("$.root.activities[0].value.expression.value", Text(finding, "path"));
        Assert.Equal("JavaScript could not be parsed: Unexpected token ';' (line 1, column 34).", Text(finding, "message"));
        Assert.Equal("Correct the JavaScript in the Elsa 3 workflow at that position, then run the migration again.", Text(finding, "guidance"));
    }
}
