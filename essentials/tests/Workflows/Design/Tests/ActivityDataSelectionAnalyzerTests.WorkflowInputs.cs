using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Expressions.Core.Contracts;
using Elsa.Serialization.Core;
using Elsa.Serialization.SystemText;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Design.Tests;

/// <summary>
/// A workflow's inputs are its request members, keyed by name, so a workflow offers the request read of an input
/// rather than an <c>Input</c> read; a stored <c>Input</c> read is still admitted, because publication lowers it to that
/// request read. A reusable body, whose inputs are its boundary's, keeps offering <c>Input</c>.
/// </summary>
public sealed partial class ActivityDataSelectionAnalyzerTests
{
    private static readonly InputDefinition RenamedInput = new("customer-ref", "customer", new("String"), null, "Customer", null, true);

    [Theory]
    [InlineData("Int32")]
    [InlineData("DateTime")]
    [InlineData("contributed-enum")]
    public async Task Intrinsic_value_target_accepts_null_whatever_the_variable_type(string alias)
    {
        // A variable accepts null whatever its type (ADR 0045 section 2); no type descriptor is consulted for it.
        using var provider = Provider(services => new SerializationFeature().ConfigureServices(services));
        provider.GetRequiredService<IWellKnownTypeRegistry>().RegisterType(typeof(MetadataChoice), "Acme.Choice");
        var type = new TypeReference(alias == "contributed-enum" ? TypeAliasConvention.CanonicalAlias(typeof(MetadataChoice)) : alias);
        var intrinsic = Node("set") with { Intrinsic = new(AuthoredWorkflowIntrinsicKind.Set, type, new("choice")) };
        var document = Document(Sequence(intrinsic)) with { Variables = [new("choice", "Choice", type, null, null)] };
        var result = await Analyzer(provider).AnalyzeAsync(document, new("set", "value"));
        Assert.Empty(result.Findings);
        Assert.True(result.Target!.IsNullable);
    }

    private enum MetadataChoice { First = 1 }

    [Fact]
    public async Task A_workflow_offers_the_request_read_of_an_input_by_its_name()
    {
        using var provider = Provider();
        var document = Document(Sequence(Node("consumer"))) with { Inputs = [RenamedInput] };

        var result = await Analyzer(provider).AnalyzeAsync(document, new("consumer", "CustomerId"));

        var binding = Assert.Single(result.Sources, source => source.Id == "input:customer-ref").Binding!;
        Assert.Equal("WorkflowRequest", binding.ExpressionType);
        Assert.Equal("customer", Assert.IsType<JsonElement>(binding.Value).GetProperty("memberKey").GetString());
    }

    [Fact]
    public async Task A_reusable_body_keeps_offering_an_Input_read_of_its_boundary_input()
    {
        using var provider = Provider();
        var document = Document(Sequence(Node("consumer"))) with { ResourceKind = "ActivityDefinition", Inputs = [RenamedInput] };

        var result = await Analyzer(provider).AnalyzeAsync(document, new("consumer", "CustomerId"));

        var binding = Assert.Single(result.Sources, source => source.Id == "input:customer-ref").Binding!;
        Assert.Equal("Input", binding.ExpressionType);
        Assert.Equal("customer-ref", Assert.IsType<JsonElement>(binding.Value).GetProperty("referenceKey").GetString());
    }

    [Theory]
    [InlineData("customer-ref", true)]
    [InlineData("customer", false)]
    public async Task A_stored_workflow_level_Input_read_is_admitted_by_its_reference_key(string referenceKey, bool admitted)
    {
        using var provider = Provider();
        var document = Document(Sequence(Node("consumer", Input(new(JsonSerializer.SerializeToElement(new { referenceKey }), "Input")))))
            with { Inputs = [RenamedInput] };

        var result = await Analyzer(provider).AnalyzeAsync(document);

        if (admitted)
            Assert.Empty(result.Findings);
        else
            Assert.Equal("ActivityData/UnknownInput", Assert.Single(result.Findings).Type);
    }
}
