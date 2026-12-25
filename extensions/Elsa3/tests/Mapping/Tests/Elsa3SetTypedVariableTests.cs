using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Serialization.Core;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// A Set Variable that stores a script's result in a typed variable (#6793): the converted script gives the value Elsa 3
/// stored, by the rules spec 1228 research R-5 read from Elsa 3.6.3.
/// </summary>
public sealed class Elsa3SetTypedVariableTests
{
    [Theory]
    [InlineData("Int32", "2 + 1", "3")]
    [InlineData("Int32", "5 / 2", "2")]
    [InlineData("Int32", "7 / 2", "4")]
    [InlineData("Int32", "-5 / 2", "-2")]
    [InlineData("Int32", "2.51", "3")]
    [InlineData("Int32", "' 42 '", "42")]
    [InlineData("Int32", "1 === 1", "1")]
    [InlineData("Int64", "Math.pow(2, 40)", "1099511627776")]
    [InlineData("Boolean", "1 === 2", "false")]
    [InlineData("Boolean", "[1].length", "true")]
    [InlineData("Boolean", "0", "false")]
    [InlineData("Boolean", "' True '", "true")]
    [InlineData("String", "'text'", "\"text\"")]
    [InlineData("String", "12.5", "\"12.5\"")]
    [InlineData("String", "1 === 1", "\"True\"")]
    [InlineData("String", "[{ a: 1 }]", "\"[{\\u0022a\\u0022:1}]\"")]
    [InlineData("Double", "'1.5e2'", "150")]
    [InlineData("Double", "1 / 4", "0.25")]
    [InlineData("Decimal", "0.1 + 0.2", "0.3")]
    [InlineData("Decimal", "'12.50'", "12.5")]
    [InlineData("Int32", "null", "null")]
    [InlineData("String", "undefined", "null")]
    [InlineData("String", "1, 2", "\"2\"")]
    [InlineData("String", "(function (String) { return String(1); })(x => x)", "\"1\"")]
    [InlineData("String", "(function ({ text: String }) { return String(1); })({ text: x => x })", "\"1\"")]
    [InlineData("String", "(function () { const String = x => x; return String(1); })()", "\"1\"")]
    [InlineData("String", "(function () { function String(x) { return x; } return String(1); })()", "\"1\"")]
    [InlineData("String", "(function (String) { String = x => x; return String(1); })()", "\"1\"")]
    public async Task A_script_stores_the_value_Elsa_3_stored(string type, string script, string stored)
    {
        var definition = await ConvertAsync(type, $"return {script};");

        Assert.Equal(type, definition.ResultType.Alias);
        var value = await PortableJavaScript.EvaluateAsync(definition);
        Assert.True(JsonElement.DeepEquals(JsonElement.Parse(stored), value), $"{value.GetRawText()} instead of {stored}");
    }

    [Theory]
    [InlineData("Int32", "'12.5'")]
    [InlineData("Int32", "Math.pow(2, 31)")]
    [InlineData("Int32", "[1]")]
    [InlineData("Int32", "Number('acme')")]
    [InlineData("Boolean", "'yes'")]
    [InlineData("Boolean", "({})")]
    [InlineData("String", "Math.pow(10, 15)")]
    [InlineData("Double", "'acme'")]
    [InlineData("Decimal", "'1234567890.1234567'")]
    public async Task A_value_that_cannot_be_stored_as_Elsa_3_did_fails_and_names_the_variable(string type, string script)
    {
        var definition = await ConvertAsync(type, $"return {script};");

        var failure = await Assert.ThrowsAnyAsync<Exception>(async () => await PortableJavaScript.EvaluateAsync(definition));
        Assert.Contains($"The value for variable 'AcmeTotal' cannot be converted to {type}.", failure.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Int32", "5")]
    [InlineData("Boolean", "1 === 2")]
    [InlineData("String", "'a' + 'b'")]
    public async Task A_script_that_shows_the_right_kind_stays_as_it_is(string type, string script) =>
        Assert.Equal(script, (await ConvertAsync(type, script)).Source);

    [Theory]
    [InlineData("DateTime")]
    [InlineData("Guid")]
    public async Task A_type_without_a_rule_is_refused(string type)
    {
        var result = await MigrateAsync(type, "return '2026-01-31';");

        var diagnostic = Assert.Single(result.Diagnostics, diagnostic => diagnostic.IsError);
        Assert.Equal(Elsa3ImportDiagnosticCodes.SetVariableTypedFromExpression, diagnostic.Code);
    }

    private static async Task<ExpressionDefinition> ConvertAsync(string type, string script)
    {
        var result = await MigrateAsync(type, script);
        Assert.True(result.Succeeded, string.Join(Environment.NewLine, result.Diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}")));
        return JsonSerializer.SerializeToElement(Input(Node(result.Value!.State, "set"), "value").Value.Value, JsonBaseline.Options)
            .Deserialize<ExpressionDefinition>(JsonBaseline.Options)!;
    }

    private static Task<Elsa3MigrationResult<Elsa3ConvertedDefinition>> MigrateAsync(string type, string script)
    {
        var set = Activity("set", "Elsa.SetVariable", ("value", Expression("JavaScript", script, "Object")));
        set.AdditionalProperties["variable"] = JsonSerializer.SerializeToElement(new { id = "t", name = "AcmeTotal", typeName = type });
        return Elsa3HttpRequestProjectionTests.ConvertAsync(Sequence("root", set), new Elsa3Variable { Id = "t", Name = "AcmeTotal", TypeName = type });
    }
}
