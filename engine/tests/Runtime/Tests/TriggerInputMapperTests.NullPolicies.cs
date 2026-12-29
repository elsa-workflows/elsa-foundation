using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed partial class TriggerInputMapperTests
{
    [Fact]
    public async Task Model_targets_keep_declared_defaults_without_native_optional_completion()
    {
        var mapper = Mapper();
        var contract = Contract(new WorkflowDeclaredInput("optional", new("String"), false),
            new WorkflowDeclaredInput("required", new("Int32"), true, Json("7")));
        var model = mapper.ValidateMappings(contract, [], TriggerInputSemantics.ModelOwned);
        Assert.True(model.IsValid);
        var mapped = await mapper.MapAsync(contract, [], Json("{}"), TriggerInputSemantics.ModelOwned);
        Assert.True(mapped.IsValid);
        Assert.Equal(7, mapped.NormalizedInputs["required"].GetInt32());
        Assert.False(mapped.NormalizedInputs.ContainsKey("optional"));
        Assert.False(mapper.ValidateMappings(contract, []).IsValid);
    }

    [Fact]
    public async Task Literal_and_source_nulls_are_accepted_whatever_the_type()
    {
        var mapper = Mapper();
        var contract = Contract(new WorkflowDeclaredInput("count", new("Int32"), true));
        TriggerInputMapping[] literal = [new("count", new TriggerLiteralBinding(Json("null")))];
        foreach (var result in new[]
                 {
                     mapper.ValidateMappings(contract, literal),
                     await mapper.MapAsync(contract, literal, Json("{}")),
                     await mapper.MapAsync(contract, [new("count", new TriggerSourceBinding(["count"]))], Json("{\"count\":null}"))
                 })
        {
            Assert.True(result.IsValid);
            Assert.Equal(JsonValueKind.Null, result.NormalizedInputs["count"].ValueKind);
        }
    }

    [Fact]
    public async Task Trigger_owned_undefined_is_refused()
    {
        var evaluator = new RecordingEvaluator(request =>
        {
            Assert.False(request.UndefinedAsNull);
            return default;
        });
        var expression = new TriggerExpressionBinding("JavaScript", "undefined", new("String"), Json("{}"),
            ExpressionCapabilityProfiles.BindingReadonlyV1, new Dictionary<string, TriggerValueBinding>());
        var result = await Mapper(evaluator, "JavaScript").MapAsync(
            Contract(new WorkflowDeclaredInput("value", new("String"), false)),
            [new("value", expression)], Json("{}"));
        Assert.False(result.IsValid);
        Assert.Equal("triggers.mapping.expression-undefined", Assert.Single(result.Findings).ReasonCode);
    }
}
