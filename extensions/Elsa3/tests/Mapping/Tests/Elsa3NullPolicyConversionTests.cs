using System.Text.Json;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;
using static Elsa3.Mapping.Tests.Elsa3FlowchartDiagnosticsTests;

namespace Elsa3.Mapping.Tests;

public sealed class Elsa3NullPolicyConversionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Converted_policy_choices_are_portable_definition_data(bool apply)
    {
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(),
            ConversionServices.Definition(Sequence("root", Write("write"))),
            feature: new Elsa3MappingFeature { ApplyElsa3NullPolicies = apply });
        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics.Select(item => item.Message)));
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var imported = JsonSerializer.Deserialize<WorkflowDefinitionState>(JsonSerializer.Serialize(result.Value!.State, options), options)!;
        Assert.Equal(apply, imported.StrategyOptions?.NullHandling?.DefaultOnNull == true);
        Assert.Equal(apply, imported.StrategyOptions?.NullHandling?.UndefinedAsNull == true);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "ELS3-NULL-POLICIES");
    }

    [Theory]
    [InlineData(false, "DateTime")]
    [InlineData(true, "DateTime")]
    [InlineData(false, "Int32")]
    [InlineData(true, "Int32")]
    public async Task Array_variable_targets_accept_literal_null_under_either_policy(bool apply, string alias)
    {
        var source = ConversionServices.Definition(Sequence("root", Activity("set", "Elsa.SetVariable",
            ("variable", JsonSerializer.SerializeToElement(new { id = "target" })),
            ("value", JsonSerializer.SerializeToElement(new { typeName = alias, expression = new { type = "Literal", value = (object?)null } })))));
        source.Variables.Add(new Elsa3Variable { Id = "target", Name = "target", TypeName = alias, IsArray = true });
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), source,
            feature: new Elsa3MappingFeature { ApplyElsa3NullPolicies = apply });
        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics.Select(item => item.Message)));
        Assert.Equal(CollectionKind.Array, Assert.Single(result.Value!.State.Variables).Type.CollectionKind);
    }

    /// <summary>
    /// #6466: Elsa 3 held null in an input that was not supplied, whatever its type. An authored input accepts null
    /// whatever its type (ADR 0045 §2), so the input converts with its type and needs no default.
    /// </summary>
    [Theory]
    [InlineData("DateTime")]
    [InlineData("Guid")]
    [InlineData("Int32")]
    [InlineData("Boolean")]
    public async Task An_optional_input_converts_with_its_type_and_no_default(string alias)
    {
        var source = ConversionServices.Definition(Sequence("root", Write("write")));
        source.Inputs = [new Elsa3WorkflowArgumentDefinition { Name = "value", Type = alias }];
        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), source);
        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics.Select(item => item.Message)));
        var input = Assert.Single(result.Value!.State.Inputs);
        Assert.Equal(new TypeReference(alias), input.Type);
        Assert.False(input.IsRequired);
        Assert.Null(input.DefaultValue);
    }
}
