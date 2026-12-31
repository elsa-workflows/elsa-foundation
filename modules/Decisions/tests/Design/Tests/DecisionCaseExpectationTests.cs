using System.Text.Json;
using Elsa.Decisions.Core;
using Elsa.Decisions.Persistence.Core;
using Elsa.Serialization.Core;

namespace Elsa.Decisions.Design.Tests;

public sealed class DecisionCaseExpectationTests
{
    [Theory]
    [InlineData("BudgetExceeded", null)]
    [InlineData("Cancelled", null)]
    [InlineData("Success", null)]
    [InlineData("NoMatch", null)]
    [InlineData("Success", "12345678901234567890123456789012345")]
    [InlineData("Success", "0.00000000000000000000000000001")]
    [InlineData("Success", "1\n")]
    [InlineData("Success", "+-1")]
    public async Task Invalid_expectations_write_neither_a_case_nor_an_operation(string status, string? number)
    {
        await using var fixture = await Fixture.Create();
        var caller = fixture.Caller;
        var asset = await fixture.Service.SaveAsync(caller, null, new("create", "Validation", Fixture.Xml));
        var expected = number is null ? RawNull : Tagged("number", number);
        var request = new SaveDecisionCaseRequest("case", "Invalid", Fixture.Input("1"), status, expected);

        var error = await Assert.ThrowsAsync<DecisionDesignException>(
            () => fixture.Service.SaveCaseAsync(caller, asset.Id, null, request));

        Assert.Equal("invalid", error.Code);
        Assert.Empty(await fixture.Reader.ListCasesAsync(caller.TenantId, asset.Id));
        Assert.Null(await fixture.Reader.FindOperationAsync(new(caller.TenantId, caller.SubjectId, "case")));
    }

    [Theory]
    [InlineData("HitPolicyViolation")]
    [InlineData("NoMatch")]
    public async Task A_rule_error_has_a_raw_null_but_no_match_has_a_tagged_null(string status)
    {
        await using var fixture = await Fixture.Create();
        var xml = status == "HitPolicyViolation"
            ? Fixture.Xml.Replace("&gt; 1000", "-")
            : Fixture.Xml.Replace("&lt;= 1000", "&lt; 0").Replace("&gt; 1000", "&lt; 0");
        var expected = status == "NoMatch" ? Tagged("null", null) : RawNull;

        var comparison = await RunCaseAsync(fixture, xml, expected, status);

        Assert.True(comparison.Passed);
        Assert.Equal(status, comparison.Status);
        Assert.Null(comparison.FailurePath);
    }

    [Theory]
    [InlineData("9007199254740993.0", "9007199254740993")]
    [InlineData("+001234567890123456789012345678901234.00", "1234567890123456789012345678901234")]
    [InlineData("-0.000", "0")]
    public async Task Numeric_comparisons_are_exact_and_preserve_the_saved_spelling(string number, string result)
    {
        await using var fixture = await Fixture.Create();
        var xml = NumericTable(result);
        var caller = fixture.Caller;
        var asset = await fixture.Service.SaveAsync(caller, null, new("create", "Exact", xml));
        var item = await fixture.Service.SaveCaseAsync(caller, asset.Id, null,
            new("case", "Exact", Fixture.Input("950"), "Success", Tagged("number", number)));

        var stored = await fixture.Reader.FindCaseAsync(caller.TenantId, asset.Id, item.Id);
        Assert.Equal(number, stored!.ExpectedResult.GetProperty("value").GetString());
        var run = await fixture.Service.TestAsync(caller, asset.Id,
            new("run", asset.SourceHash, [new(item.Id, item.Revision)], asset.Revision));

        Assert.True(run.Passed);
        Assert.Equal(result, Assert.Single(run.Comparisons).Actual!.Value.GetProperty("value").GetString());
    }

    [Fact]
    public async Task A_previously_saved_out_of_range_number_remains_readable_and_fails_the_comparison()
    {
        await using var fixture = await Fixture.Create();
        var caller = fixture.Caller;
        var xml = NumericTable("1");
        var asset = await fixture.Service.SaveAsync(caller, null, new("create", "Existing case", xml));
        const string number = "12345678901234567890123456789012345";
        var saved = await fixture.Writer.SaveCaseAsync(new(caller.TenantId, caller.SubjectId, "existing"),
            new(asset.Id, null, null, "Existing", Fixture.Input("1"), "Success", Tagged("number", number), false));

        var run = await fixture.Service.TestAsync(caller, asset.Id,
            new("test", asset.SourceHash, [new(saved.Id, saved.Revision)], asset.Revision));

        var comparison = Assert.Single(run.Comparisons);
        Assert.False(comparison.Passed);
        Assert.Equal("$", comparison.FailurePath);
        Assert.Equal(number, comparison.Expected!.Value.GetProperty("value").GetString());
    }

    [Theory]
    [InlineData("Automatic", "Manager", null)]
    [InlineData("Manager", "Automatic", "$[0].value")]
    [InlineData("Automatic", "Unexpected", "$[1].value")]
    public async Task Rule_order_compares_rows_in_order_and_reports_the_first_difference(string first, string second, string? path)
    {
        await using var fixture = await Fixture.Create();
        var xml = Fixture.Xml.Replace("UNIQUE", "RULE ORDER").Replace("&gt; 1000", "-");
        var expected = JsonSerializer.SerializeToElement(
            new[] { new DecisionValue("string", first), new DecisionValue("string", second) }, JsonBaseline.Options);

        var comparison = await RunCaseAsync(fixture, xml, expected, "Success");

        Assert.Equal(path is null, comparison.Passed);
        Assert.Equal(path, comparison.FailurePath);
    }

    private static async Task<DecisionCaseComparison> RunCaseAsync(Fixture fixture, string xml, JsonElement expected, string status)
    {
        var caller = fixture.Caller;
        var asset = await fixture.Service.SaveAsync(caller, null, new("create", "Approval", xml));
        var item = await fixture.Service.SaveCaseAsync(caller, asset.Id, null,
            new("case", "Approval", Fixture.Input("1"), status, expected));
        var run = await fixture.Service.TestAsync(caller, asset.Id,
            new("test", asset.SourceHash, [new(item.Id, item.Revision)], asset.Revision));
        return Assert.Single(run.Comparisons);
    }

    private static string NumericTable(string result) => Fixture.Xml
        .Replace("typeRef=\"string\"", "typeRef=\"number\"")
        .Replace("\"Automatic\"", result)
        .Replace("\"Manager\"", "0");

    private static JsonElement RawNull => JsonSerializer.SerializeToElement<object?>(null, JsonBaseline.Options);

    private static JsonElement Tagged(string kind, string? value) =>
        JsonSerializer.SerializeToElement(new DecisionValue(kind, value), JsonBaseline.Options);
}
