using Innovation.ActivityComposition.Foundation;
using Xunit;
using static Innovation.ActivityComposition.Tests.Example;

namespace Innovation.ActivityComposition.Tests;

public sealed class AuthorityTests
{
    private static readonly ActivityContract Review = new("Partner.Review", "1.0.0");
    private static readonly ActivityContract Delay = new("Elsa.Delay", "1.0.0");
    private readonly ActivityProjection _projection = new(Structures(), Catalog());

    private static CompositionCatalog Disagreement(bool reverse = false)
    {
        var a = new Declarations().For<MaySuspend>(Review, true, "A reviewer can take days.");
        var b = new Declarations().For<MaySuspend>(Review, false, "The review completes locally.");
        var catalog = new CompositionCatalog().WithSuspension().Trust("Acme").Trust("Contoso");
        return reverse ? catalog.Add("Contoso", b).Add("Acme", a) : catalog.Add("Acme", a).Add("Contoso", b);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Order_does_not_resolve_a_dispute_or_block_unrelated_work(bool reverse)
    {
        var analysis = Disagreement(reverse).Build(ExecutionRules.Children);
        var report = analysis.Inspect(await _projection.ReadAsync(Steps(Leaf("review", "custom-v1"))));
        var result = report.Results[MaySuspend.Id];
        Assert.Equal(Answer.Unknown, result.Effective);
        Assert.True(result.HasConflict);
        var claims = Assert.Single(report.Children).Results[MaySuspend.Id].Claims;
        Assert.Equal(["Acme", "Contoso"], claims.Select(claim => claim.Provider));
        Assert.Equal([Answer.Yes, Answer.No], claims.Select(claim => claim.Fact.Value));
        var error = NonSuspendingBody.Validate(report.Results);
        Assert.Equal("Composition/ConflictingSuspension", error?.Type);
        Assert.Equal("steps/Sequence.Activities/review", error?.Path);
        var unrelated = analysis.Analyze(await _projection.ReadAsync(Leaf("log", "write-v1")));
        Assert.Null(NonSuspendingBody.Validate(unrelated));
    }

    [Fact]
    public async Task Decisive_sibling_preserves_the_dispute_while_an_unreachable_branch_is_excluded()
    {
        var analysis = Disagreement().Build(ExecutionRules.Children);
        var review = Leaf("review", "custom-v1");
        var timer = Leaf("timer", "delay-v1");
        var result = analysis.Analyze(await _projection.ReadAsync(Steps(review, timer)));
        Assert.True(result[MaySuspend.Id].HasConflict);
        Assert.Equal("Composition/MaySuspend", NonSuspendingBody.Validate(result)?.Type);
        var branch = await _projection.ReadAsync(Branch(review, timer, false));
        Assert.False(analysis.Analyze(branch)[MaySuspend.Id].HasConflict);
    }

    [Theory]
    [InlineData("Acme", Answer.Yes)]
    [InlineData("Contoso", Answer.No)]
    public async Task Explicit_selection_is_scoped_to_the_configured_catalog(string provider, Answer expected)
    {
        var catalog = Disagreement();
        var original = catalog.Build(ExecutionRules.Children);
        var selected = catalog.Select<MaySuspend>(Review, provider).Build(ExecutionRules.Children);
        var review = await _projection.ReadAsync(Leaf("review", "custom-v1"));
        Assert.True(original.Analyze(review)[MaySuspend.Id].HasConflict);
        var result = selected.Analyze(review)[MaySuspend.Id];
        Assert.False(result.HasConflict);
        Assert.Equal(provider, Assert.Single(result.Claims).Provider);
        Assert.Equal(expected, result.Effective);
        Assert.NotEqual(provider, Assert.Single(selected.Rejected).Provider);
        var next = review with { Contract = Review with { Version = "2.0.0" } };
        Assert.Equal(Answer.Unknown, selected.Analyze(next)[MaySuspend.Id].Effective);
    }

    [Fact]
    public async Task Owner_cannot_be_overridden_even_by_an_explicitly_trusted_provider()
    {
        var attempted = new Declarations().For<MaySuspend>(Delay, _ => throw new InvalidOperationException());
        var catalog = new CompositionCatalog().WithSuspension().Add("Other", attempted).Trust("Other");
        var analysis = catalog.Build(ExecutionRules.Children);
        Assert.Contains("Protected", Assert.Single(analysis.Rejected).Reason);
        var timer = await _projection.ReadAsync(Leaf("timer", "delay-v1"));
        Assert.Equal(Answer.Yes, analysis.Analyze(timer)[MaySuspend.Id].Effective);
        Assert.Throws<InvalidOperationException>(() =>
            catalog.Select<MaySuspend>(Delay, "Other").Build(ExecutionRules.Children));
    }

    [Fact]
    public async Task Untrusted_facts_cannot_establish_safety_and_never_run()
    {
        var ignored = new Declarations().For<MaySuspend>(Review, _ => throw new InvalidOperationException());
        var catalog = new CompositionCatalog().WithSuspension().Add("Ignored", ignored);
        var analysis = catalog.Build(ExecutionRules.Children);
        var result = analysis.Analyze(await _projection.ReadAsync(Leaf("review", "custom-v1")));
        Assert.Equal("Composition/UnknownSuspension", NonSuspendingBody.Validate(result)?.Type);
        Assert.Equal("Ignored", Assert.Single(analysis.Rejected).Provider);
        Assert.Throws<InvalidOperationException>(() =>
            catalog.Select<MaySuspend>(Review, "Ignored").Build(ExecutionRules.Children));
    }

    [Fact]
    public void A_selection_for_a_different_version_is_a_configuration_error() =>
        Assert.Throws<InvalidOperationException>(() =>
            Disagreement().Select<MaySuspend>(Review with { Version = "2.0.0" }, "Acme").Build(ExecutionRules.Children));

    [Fact]
    public async Task Matching_claims_retain_both_sources()
    {
        var facts = new Declarations().For<MaySuspend>(Review, false, "Local review.");
        var analysis = new CompositionCatalog().WithSuspension().Add("A", facts).Trust("A")
            .Add("B", facts).Trust("B").Build(ExecutionRules.Children);
        var result = analysis.Analyze(await _projection.ReadAsync(Leaf("review", "custom-v1")))[MaySuspend.Id];
        Assert.Equal(Answer.No, result.Effective);
        Assert.False(result.HasConflict);
        Assert.Equal(2, result.Claims.Count);
    }

    [Fact]
    public async Task Unknown_abstains_without_hiding_an_independent_trusted_answer()
    {
        var analysis = new CompositionCatalog().WithSuspension()
            .Add("A", new Declarations().For<MaySuspend>(Review, _ => new(Answer.Unknown, "No evidence."))).Trust("A")
            .Add("B", new Declarations().For<MaySuspend>(Review, true, "May wait.")).Trust("B")
            .Build(ExecutionRules.Children);
        var result = analysis.Analyze(await _projection.ReadAsync(Leaf("review", "custom-v1")))[MaySuspend.Id];
        Assert.Equal(Answer.Yes, result.Effective);
        Assert.False(result.HasConflict);
        Assert.Equal(Answer.Unknown, result.Claims[0].Fact.Value);
    }

    [Fact]
    public void Undeclared_characteristics_and_invalid_values_cannot_silently_grant_safety()
    {
        var facts = new Declarations().For<MaySuspend>(Review, false, "Local review.");
        Assert.Throws<InvalidOperationException>(() =>
            new CompositionCatalog().Add("A", facts).Trust("A").Build(ExecutionRules.Children));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Fact((Answer)42, "Invalid."));
    }
}
