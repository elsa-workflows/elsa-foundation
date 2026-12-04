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
        var guidance = Text(finding, "guidance");
        Assert.StartsWith("Elsa 3 took the value of the last statement that ran as the script's result when no return ran. Elsa 4 runs the script as a function body", guidance, StringComparison.Ordinal);
        Assert.Contains("In Elsa 3, make every path through the script end in a return, then run the migration again.", guidance, StringComparison.Ordinal);
        Assert.Contains("Before: 'if (acmeOrder.paid) { return 'Paid' }'. After: 'if (acmeOrder.paid) { return 'Paid' } return null;'.", guidance, StringComparison.Ordinal);
        Assert.Contains("Check, for each path that had no return, what the script gave in Elsa 3", guidance, StringComparison.Ordinal);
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
        var guidance = Text(finding, "guidance");
        Assert.StartsWith("Elsa 3 looked a name up only when the line that uses it ran", guidance, StringComparison.Ordinal);
        Assert.Contains("(1) A variable of the script: the script declares 'validationErrors', so write 'validationErrors' where it has 'validationerrors'", guidance, StringComparison.Ordinal);
        Assert.Contains("(2) A text value: put it in quotes.", guidance, StringComparison.Ordinal);
        Assert.Contains("(3) A workflow variable or input: read it with its accessor", guidance, StringComparison.Ordinal);
        Assert.Contains("(4) Only when 'validationerrors' is a custom global the Elsa 3 host registered: ", guidance, StringComparison.Ordinal);
        Assert.Contains("Check which of these the script means before changing it", guidance, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_undeclared_name_without_a_near_match_is_told_to_check_the_spelling_or_quote_it()
    {
        var definition = await AssessAsync(SetVariable("Object", "var items = [getClaim()]; return items.filter(e => error in e);"), Claim);

        var finding = Assert.Single(Errors(definition));
        Assert.Equal("ELS3-JS-HOST-FUNCTION-MISSING", Text(finding, "code"));
        var guidance = Text(finding, "guidance");
        Assert.Contains("(1) A variable of the script: write 'error' as the script declares it", guidance, StringComparison.Ordinal);
        Assert.Contains("Before: 'acmeItems.filter(item => error in item)'. After: 'acmeItems.filter(item => 'error' in item)'.", guidance, StringComparison.Ordinal);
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
        var guidance = Text(finding, "guidance");
        Assert.StartsWith("Elsa 3 parsed a script only when its activity ran", guidance, StringComparison.Ordinal);
        Assert.Contains("In Elsa 3, correct the JavaScript at the line and column this finding gives (counted inside the script, from 1), then run the migration again.", guidance, StringComparison.Ordinal);
        Assert.Contains("Before: ", guidance, StringComparison.Ordinal);
        Assert.Contains("After: ", guidance, StringComparison.Ordinal);
    }
}
