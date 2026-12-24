using System.Text.Json;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #6434: Elsa 3's <c>InputJsonConverter</c> reads only an input's <c>expression</c>. An input with a
/// <c>memoryReference</c> and no expression was no input at all, so the activity ran with the member unset, whether or
/// not the reference's id is a workflow variable's. It converts as the same activity without the member.
/// </summary>
public sealed class Elsa3MemoryOnlyInputTests
{
    [Theory]
    [InlineData("id-Flag", "true")]
    [InlineData("id-Flag", "false")]
    [InlineData("id-nothing", "true")]
    public async Task A_condition_that_is_only_a_memory_reference_is_unset(string memoryId, string flag)
    {
        var variable = new Elsa3Variable { Id = "id-Flag", Name = "Flag", TypeName = "Boolean", Value = flag };
        var only = await ConvertAsync(Activity("subject", "Elsa.If", ("condition", Captured(memoryId, "Boolean"))), variable);
        var absent = await ConvertAsync(Activity("subject", "Elsa.If"), variable);

        AssertSame(absent, only);
    }

    [Theory]
    [InlineData("id-Note")]
    [InlineData("id-nothing")]
    public async Task A_text_that_is_only_a_memory_reference_is_unset(string memoryId)
    {
        var variable = new Elsa3Variable { Id = "id-Note", Name = "Note", TypeName = "String", Value = "acme" };
        var only = await ConvertAsync(Activity("subject", "Elsa.WriteLine", ("text", Captured(memoryId, "String"))), variable);
        var absent = await ConvertAsync(Activity("subject", "Elsa.WriteLine"), variable);

        AssertSame(absent, only);
    }

    [Theory]
    [InlineData("id-Note")]
    [InlineData("id-nothing")]
    public async Task A_required_input_that_is_only_a_memory_reference_is_reported_as_unbound(string memoryId)
    {
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(
            Sequence("root", Activity("subject", "Elsa.SetOutput", ("outputName", Literal("Decision")), ("outputValue", Captured(memoryId, "Object")))),
            variables: [new Elsa3Variable { Id = "id-Note", Name = "Note", TypeName = "String", Value = "acme" }],
            outputs: [new Elsa3WorkflowArgumentDefinition { Name = "Decision", Type = "Object" }]));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.RequiredInputUnbound);
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code == Elsa3ImportDiagnosticCodes.DanglingReference);
    }

    [Fact]
    public async Task An_explicit_variable_expression_still_reads_the_variable()
    {
        var result = await ConvertAsync(
            Activity("subject", "Elsa.WriteLine", ("text", JsonDocument.Parse(
                """{ "typeName": "String", "expression": { "type": "Variable", "value": { "id": "id-Note", "name": "Note", "typeName": "String" } }, "memoryReference": { "id": "subject:input-1" } }""").RootElement.Clone())),
            new Elsa3Variable { Id = "id-Note", Name = "Note", TypeName = "String", Value = "acme" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains("id-Note", JsonSerializer.Serialize(Node(result.Value!.State, "subject").Inputs, Elsa.Serialization.Core.JsonBaseline.Options), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_output_capture_into_a_variable_is_kept()
    {
        var variable = new Elsa3Variable { Id = "id-Note", Name = "Note", TypeName = "Object" };
        var captured = await ConvertAsync(Activity("subject", "Elsa.RunJavaScript", ("script", Literal("return 1;")), ("result", Captured("id-Note"))), variable);

        Assert.True(captured.Succeeded, Describe(captured.Diagnostics));
        Assert.Contains("id-Note", JsonSerializer.Serialize(Node(captured.Value!.State, "subject"), Elsa.Serialization.Core.JsonBaseline.Options), StringComparison.Ordinal);
    }

    private static void AssertSame(Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> expected, Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> actual)
    {
        Assert.True(expected.Succeeded, Describe(expected.Diagnostics));
        Assert.True(actual.Succeeded, Describe(actual.Diagnostics));
        Assert.Equal(expected.Diagnostics.Select(diagnostic => diagnostic.Code), actual.Diagnostics.Select(diagnostic => diagnostic.Code));
        Assert.Equal(
            JsonSerializer.Serialize(Node(expected.Value!.State, "subject"), Elsa.Serialization.Core.JsonBaseline.Options),
            JsonSerializer.Serialize(Node(actual.Value!.State, "subject"), Elsa.Serialization.Core.JsonBaseline.Options));
    }

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(Elsa3Activity subject, Elsa3Variable variable) =>
        ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", subject), variables: [variable]));
}
