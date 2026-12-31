using System.Text.Json;
using Elsa3.Mapping.Services;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>
/// #6434: Elsa 3's <c>InputJsonConverter</c> reads only an input's <c>expression</c>. An input with a
/// <c>memoryReference</c> and no expression loaded as null, whether or not the reference's id is a workflow variable's.
/// It converts as a null member does (spec 267).
/// </summary>
public sealed class Elsa3MemoryOnlyInputTests
{
    [Theory]
    [InlineData("Elsa.If", "condition")]
    [InlineData("Elsa.WriteLine", "text")]
    [InlineData("Elsa.For", "step")]
    [InlineData("Elsa.For", "outerBoundInclusive")]
    [InlineData("Elsa.HttpEndpoint", "supportedMethods")]
    [InlineData("Elsa.FlowSendHttpRequest", "method")]
    [InlineData("Elsa.PublishEvent", "payload")]
    [InlineData("Elsa.RunJavaScript", "script")]
    [InlineData("Elsa.DispatchWorkflow", "workflowDefinitionId")]
    public async Task An_input_that_is_only_a_memory_reference_converts_as_null(string type, string member)
    {
        var expected = await ConvertAsync(JsonSerializer.SerializeToElement<object?>(null));

        foreach (var memoryId in new[] { "id-Note", "id-nothing" })
        {
            var actual = await ConvertAsync(Captured(memoryId, "String"));

            Assert.Equal(expected.Succeeded, actual.Succeeded);
            Assert.Equal(expected.Diagnostics.Select(diagnostic => diagnostic.Code), actual.Diagnostics.Select(diagnostic => diagnostic.Code));
            if (expected.Succeeded)
                Assert.Equal(Inputs(expected, "subject"), Inputs(actual, "subject"));
        }

        Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(JsonElement value) =>
            ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(
                Sequence("root", Activity("subject", type, (member, value))),
                variables: [new Elsa3Variable { Id = "id-Note", Name = "Note", TypeName = "String", Value = "acme" }]));
    }

    /// <summary>Elsa 3.6.3 finished with a null output (#6434).</summary>
    [Fact]
    public async Task A_workflow_output_that_is_only_a_memory_reference_is_null()
    {
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(
            Sequence("root", Activity("subject", "Elsa.SetOutput", ("outputName", Literal("Decision")), ("outputValue", Captured("id-Note", "Object")))),
            variables: [new Elsa3Variable { Id = "id-Note", Name = "Note", TypeName = "String", Value = "acme" }],
            outputs: [new Elsa3WorkflowArgumentDefinition { Name = "Decision", Type = "Object" }]));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.DoesNotContain("id-Note", Inputs(result, "subject"), StringComparison.Ordinal);
    }

    /// <summary>Elsa 3.6.3 printed a blank line for both, the id being another activity's captured output (#6434).</summary>
    [Fact]
    public async Task Inputs_that_share_a_memory_reference_with_each_other_or_an_output_are_unset()
    {
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root",
            Activity("script", "Elsa.RunJavaScript", ("script", Literal("return 1;")), ("result", Captured("shared"))),
            Activity("first", "Elsa.WriteLine", ("text", Captured("shared", "String"))),
            Activity("second", "Elsa.WriteLine", ("text", Captured("shared", "String"))))));
        var absent = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", Activity("first", "Elsa.WriteLine"))));

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Equal(Inputs(absent, "first"), Inputs(result, "first"));
        Assert.Equal(Inputs(absent, "first"), Inputs(result, "second"));
    }

    [Fact]
    public async Task An_explicit_variable_expression_still_reads_the_variable()
    {
        var result = await ConvertAsync(
            Activity("subject", "Elsa.WriteLine", ("text", JsonDocument.Parse(
                """{ "typeName": "String", "expression": { "type": "Variable", "value": { "id": "id-Note", "name": "Note", "typeName": "String" } }, "memoryReference": { "id": "subject:input-1" } }""").RootElement.Clone())),
            new Elsa3Variable { Id = "id-Note", Name = "Note", TypeName = "String", Value = "acme" });

        Assert.True(result.Succeeded, Describe(result.Diagnostics));
        Assert.Contains("id-Note", Inputs(result, "subject"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_output_capture_into_a_variable_is_kept()
    {
        var variable = new Elsa3Variable { Id = "id-Note", Name = "Note", TypeName = "Object" };
        var captured = await ConvertAsync(Activity("subject", "Elsa.RunJavaScript", ("script", Literal("return 1;")), ("result", Captured("id-Note"))), variable);

        Assert.True(captured.Succeeded, Describe(captured.Diagnostics));
        Assert.Contains("id-Note", JsonSerializer.Serialize(Node(captured.Value!.State, "subject"), Elsa.Serialization.Core.JsonBaseline.Options), StringComparison.Ordinal);
    }

    private static string Inputs(Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition> result, string nodeId) =>
        JsonSerializer.Serialize(Node(result.Value!.State, nodeId).Inputs, Elsa.Serialization.Core.JsonBaseline.Options);

    private static Task<Elsa3MigrationResult<Conversion.Elsa3ConvertedDefinition>> ConvertAsync(Elsa3Activity subject, Elsa3Variable variable) =>
        ConversionServices.ConvertAsync(RealActivityCatalog.Create(), ConversionServices.Definition(Sequence("root", subject), variables: [variable]));
}
