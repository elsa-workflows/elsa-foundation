using System.Text.Json;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Tests.Support;
using Elsa3.Models;
using Xunit;
using static Elsa3.Mapping.Tests.Elsa3BuiltInConversionTests;

namespace Elsa3.Mapping.Tests;

/// <summary>Elsa 3 let a workflow and each activity choose which values its log kept (#6793). A choice is reported, not dropped.</summary>
public sealed class Elsa3LogPersistenceTests
{
    private const string Include = """{"evaluationMode":"Strategy","strategyType":"Elsa.Workflows.LogPersistence.Strategies.Include, Elsa.Workflows.Core","expression":null}""";
    private const string Inherit = """{"evaluationMode":"Strategy","strategyType":"Elsa.Workflows.LogPersistence.Strategies.Inherit, Elsa.Workflows.Core","expression":null}""";
    private const string Script = """{"evaluationMode":"Expression","strategyType":null,"expression":{"type":"JavaScript","value":"'Include'"}}""";

    [Theory]
    [InlineData("logPersistenceConfig", $$$"""{"default":{{{Include}}},"inputs":{},"outputs":{}}""")]
    [InlineData("logPersistenceConfig", $$$"""{"default":null,"inputs":{"text":{{{Include}}}},"outputs":{}}""")]
    [InlineData("logPersistenceConfig", $$$"""{"default":null,"internalState":{{{Script}}}}""")]
    [InlineData("logPersistenceMode", """{"default":"Inherit","inputs":{"text":"Exclude"}}""")]
    public async Task A_choice_on_an_activity_is_reported(string member, string value)
    {
        var diagnostic = Assert.Single(await FindingsAsync(activity: (member, value)));

        Assert.Equal(Elsa3MigrationDiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.EndsWith($"['customProperties.{member}']", diagnostic.Path, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_choice_on_the_workflow_is_reported() =>
        Assert.Equal("$.customProperties.logPersistenceConfig", Assert.Single(await FindingsAsync(workflow: ("logPersistenceConfig", $$$"""{"default":{{{Include}}}}"""))).Path);

    [Theory]
    [InlineData("logPersistenceConfig", """{"default":null,"internalState":null,"inputs":{},"outputs":{}}""")]
    [InlineData("logPersistenceConfig", $$$"""{"default":{{{Inherit}}},"inputs":{"text":{{{Inherit}}}}}""")]
    [InlineData("logPersistenceMode", """{"default":"Inherit","inputs":{},"outputs":{}}""")]
    [InlineData("logPersistenceMode", "null")]
    public async Task Settings_that_choose_nothing_are_not_reported(string member, string value) =>
        Assert.Empty(await FindingsAsync(activity: (member, value), workflow: (member, value)));

    private static async Task<IReadOnlyList<Elsa3MigrationDiagnostic>> FindingsAsync(
        (string Member, string Value)? activity = null, (string Member, string Value)? workflow = null)
    {
        var step = Activity("step", "Elsa.WriteLine", ("text", Literal("acme")));
        if (activity is { } onActivity)
            step.CustomProperties = JsonSerializer.Deserialize<Elsa3ActivityCustomProperties>($$$"""{"{{{onActivity.Member}}}":{{{onActivity.Value}}}}""", JsonSerializerOptions.Web);
        var definition = ConversionServices.Definition(Sequence("root", step));
        if (workflow is { } onWorkflow)
            definition.CustomProperties[onWorkflow.Member] = JsonElement.Parse(onWorkflow.Value);

        var result = await ConversionServices.ConvertAsync(RealActivityCatalog.Create(), definition);

        Assert.True(result.Succeeded, string.Join(Environment.NewLine, result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        return [.. result.Diagnostics.Where(diagnostic => diagnostic.Code == Elsa3ActivityDiagnosticCodes.LogPersistenceNotCarried)];
    }
}
