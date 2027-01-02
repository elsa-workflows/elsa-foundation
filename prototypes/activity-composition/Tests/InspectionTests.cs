using System.Text.Json;
using System.Text.Json.Serialization;
using Innovation.ActivityComposition.Foundation;
using Partner.Composition;
using Xunit;
using Xunit.Abstractions;
using static Innovation.ActivityComposition.Tests.Example;

namespace Innovation.ActivityComposition.Tests;

public sealed class InspectionTests(ITestOutputHelper output)
{
    private readonly ActivityProjection _projection = new(Structures(), Catalog());
    private static readonly ActivityContract Review = new("Partner.Review", "1.0.0");
    private static readonly string PreviewKey = new SupportsPreview().Key;

    private static CompositionCatalog Configure() => new CompositionCatalog().WithSuspension()
        .Define<SupportsPreview>().Add("Preview", PreviewFacts.Create()).Owner(Review, "Preview").Trust("Preview")
        .Define<MayWriteConsole>().Add("Console", ConsoleFacts.Create()).Trust("Console");

    [Theory]
    [InlineData(true, Answer.No)]
    [InlineData(false, Answer.Yes)]
    [InlineData(null, Answer.No)]
    public async Task All_requires_every_participating_activity_to_support_preview(bool? condition, Answer expected)
    {
        var root = await _projection.ReadAsync(Steps(Branch(
            Leaf("pause", "delay-v1"), Leaf("review", "custom-v1"), condition)));
        var result = Configure().Build(ExecutionRules.Children).Analyze(root)[PreviewKey];
        Assert.Equal(expected, result.Effective);
        if (expected == Answer.Yes) Assert.Empty(result.Evidence);
        else Assert.EndsWith("If.Then/pause", Assert.Single(result.Evidence).Path);
    }

    [Fact]
    public async Task All_retains_missing_evidence_alongside_a_known_negative()
    {
        var analysis = Configure().Build(ExecutionRules.Children);
        var unknown = Leaf("call", "dispatch-v1");
        var supported = Leaf("log", "write-v1");
        var unsupported = Leaf("pause", "delay-v1");
        var incomplete = analysis.Analyze(await _projection.ReadAsync(Steps(supported, unknown)))[PreviewKey];
        Assert.Equal(Answer.Unknown, incomplete.Effective);
        var result = analysis.Analyze(await _projection.ReadAsync(Steps(unsupported, unknown)))[PreviewKey];
        Assert.Equal(Answer.No, result.Effective);
        Assert.Equal([Answer.No, Answer.Unknown], result.Evidence.Select(item => item.Fact.Value));
    }

    [Fact]
    public async Task Attribute_and_fluent_declarations_use_the_same_resolver()
    {
        var analysis = Configure().Build(ExecutionRules.Children);
        var root = await _projection.ReadAsync(Steps(Leaf("review", "custom-v1"), Leaf("log", "write-v1")));
        var children = analysis.Inspect(root).Children;
        Assert.All(children, child => Assert.Equal(Answer.Yes, child.Results[PreviewKey].Intrinsic.Value));
        Assert.Contains("simulated review", children[0].Results[PreviewKey].Intrinsic.Reason);
        Assert.Equal("Preview", Assert.Single(children[0].Results[PreviewKey].Claims).Provider);
    }

    [Fact]
    public async Task Inspection_exposes_descriptors_and_reasons_without_authored_values()
    {
        var catalog = Configure()
            .Add("Acme", new Declarations().For<MaySuspend>(Review, true, "Review waits for a response.")).Trust("Acme")
            .Add("Contoso", new Declarations().For<MaySuspend>(Review, false, "Review completes locally.")).Trust("Contoso");
        var analysis = catalog.Build(ExecutionRules.Children);
        var timer = Leaf("pause", "delay-v1", Input("Duration", "3.00:00:00"));
        var log = Leaf("log", "write-v1", Input("Text", "PRIVATE_INPUT"));
        var review = await _projection.ReadAsync(Steps(Leaf("review", "custom-v1")));
        var reports = new Dictionary<string, Inspection>();
        foreach (var condition in new bool?[] { null, false, true })
        {
            var root = await _projection.ReadAsync(Steps(Branch(timer, log, condition)));
            reports.Add(condition?.ToString() ?? "Dynamic", analysis.Inspect(root));
        }
        reports.Add("Disagreement", analysis.Inspect(review));
        reports.Add("Selected", catalog.Select<MaySuspend>(Review, "Acme").Build(ExecutionRules.Children).Inspect(review));
        Assert.True(reports["Disagreement"].Results[MaySuspend.Id].HasConflict);
        Assert.False(reports["Selected"].Results[MaySuspend.Id].HasConflict);
        Assert.Equal(3, analysis.Definitions.Count);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
        var json = JsonSerializer.Serialize(new { analysis.Definitions, reports }, options);
        Assert.DoesNotContain("PRIVATE_INPUT", json);
        Assert.Contains("steps/Sequence.Activities/check/If.Then/pause", json);
        Assert.Contains("Preview available", json);
        output.WriteLine(json);
    }
}
