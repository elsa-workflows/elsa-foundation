using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Innovation.ActivityComposition.Foundation;
using Partner.Composition;
using Xunit;
using static Innovation.ActivityComposition.Tests.Example;

namespace Innovation.ActivityComposition.Tests;

public sealed class ExecutionTests
{
    private readonly ActivityProjection _projection = new(Structures(), Catalog());
    private readonly ExecutionAnalysis _analysis = new CompositionCatalog()
        .WithSuspension().Define<MayWriteConsole>()
        .Add("Partner", ConsoleFacts.Create()).Trust("Partner")
        .Build(ExecutionRules.Children);

    private async Task<Assessment> Suspend(ActivityNode node) =>
        _analysis.Analyze(await _projection.ReadAsync(node))[MaySuspend.Id];

    [Fact]
    public async Task Sequence_with_inline_work_cannot_suspend()
    {
        var result = await Suspend(Steps(Leaf("log", "write-v1")));
        Assert.Equal(Answer.No, result.Effective);
        Assert.Empty(result.Evidence);
    }

    [Fact]
    public async Task Runtime_condition_preserves_the_path_to_the_timer_and_the_partner_fact()
    {
        var tree = await _projection.ReadAsync(Steps(Branch(
            Leaf("pause", "delay-v1", Input("Duration", "3.00:00:00")), Leaf("log", "write-v1"))));
        var results = _analysis.Analyze(tree);
        var wait = results[MaySuspend.Id];
        Assert.Equal(Answer.No, wait.Intrinsic.Value);
        Assert.Equal(Answer.Yes, wait.Effective);
        Assert.Equal("steps/Sequence.Activities/check/If.Then/pause", Assert.Single(wait.Evidence).Path);
        var console = results["partner.may-write-console"];
        Assert.Equal(Answer.Yes, console.Effective);
        Assert.Equal("steps/Sequence.Activities/check/If.Else/log", Assert.Single(console.Evidence).Path);
        Assert.NotEqual(typeof(MayWriteConsole).Assembly, typeof(ExecutionAnalysis).Assembly);
    }

    [Theory]
    [InlineData(true, Answer.Yes, Answer.No)]
    [InlineData(false, Answer.No, Answer.Yes)]
    public async Task Both_characteristics_use_the_same_reachable_branch(bool condition, Answer wait, Answer console)
    {
        var tree = await _projection.ReadAsync(Steps(Branch(
            Leaf("pause", "delay-v1"), Leaf("log", "write-v1"), condition)));
        var results = _analysis.Analyze(tree);
        Assert.Equal(wait, results[MaySuspend.Id].Effective);
        Assert.Equal(console, results["partner.may-write-console"].Effective);
    }

    [Theory]
    [InlineData(null, Answer.No)]
    [InlineData(false, Answer.No)]
    [InlineData(true, Answer.Yes)]
    public async Task Same_child_target_different_wait_policy(bool? wait, Answer expected)
    {
        var child = (DefinitionId: "three-day-delay", Root: Steps(Leaf("timer", "delay-v1", Input("Duration", "3.00:00:00"))));
        Assert.Equal(Answer.Yes, (await Suspend(child.Root)).Effective);

        var inputs = new List<ArgumentState> { Input("WorkflowDefinitionId", child.DefinitionId) };
        if (wait.HasValue) inputs.Add(Input("WaitForCompletion", wait.Value));
        var result = await Suspend(Steps(Leaf("call", "dispatch-v1", [.. inputs])));
        Assert.Equal(expected, result.Effective);
        if (wait == true) Assert.Contains("WaitForCompletion", Assert.Single(result.Evidence).Fact.Reason);
    }

    [Fact]
    public async Task Each_occurrence_uses_its_own_inputs_and_never_executes_an_expression()
    {
        var node = Steps(
            Leaf("first", "dispatch-v1", Input("WaitForCompletion", false)),
            Leaf("second", "dispatch-v1", Input("WaitForCompletion", "flag", "Input")));
        var result = await Suspend(node);
        Assert.Equal(Answer.Yes, result.Effective);
        Assert.EndsWith("/second", Assert.Single(result.Evidence).Path);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("custom-v1")]
    public async Task Missing_evidence_survives_aggregation(string version)
    {
        var unknown = Leaf("review", version);
        Assert.Equal(Answer.Unknown, (await Suspend(Steps(unknown, Leaf("log", "write-v1")))).Effective);
        var mixed = await Suspend(Steps(unknown, Leaf("timer", "delay-v1")));
        Assert.Equal(Answer.Yes, mixed.Effective);
        Assert.Contains(mixed.Evidence, item => item.Fact.Value == Answer.Unknown && item.Path.EndsWith("/review"));
    }

    [Fact]
    public async Task Missing_structure_handler_cannot_prove_absence()
    {
        var steps = Steps(Leaf("timer", "delay-v1"));
        var result = await Suspend(steps with { Structure = new("partner.unknown", "1", steps.Structure!.Payload) });
        Assert.Equal(Answer.Unknown, result.Effective);
        Assert.Contains("Missing structure handler", Assert.Single(result.Evidence).Fact.Reason);
    }

    [Fact]
    public async Task Unbound_condition_uses_the_else_branch()
    {
        var node = Branch(Leaf("log", "write-v1"), Leaf("pause", "delay-v1")) with { Inputs = [] };
        Assert.EndsWith("/If.Else/pause", Assert.Single((await Suspend(node)).Evidence).Path);
    }

    [Fact]
    public async Task Unmodelled_background_placement_cannot_inherit_an_inline_guarantee()
    {
        var node = Leaf("log", "write-v1") with { ExecutionPlacement = ActivityExecutionPlacement.Background };
        var wait = await Suspend(Steps(node));
        Assert.Equal(Answer.Unknown, wait.Effective);
        Assert.Contains("Background", Assert.Single(wait.Evidence).Fact.Reason);
    }

    [Fact]
    public async Task A_projectable_structure_does_not_establish_execution_semantics()
    {
        var composite = Steps(Leaf("timer", "delay-v1")) with { ActivityVersionId = "custom-v1" };
        var tree = await _projection.ReadAsync(composite);
        Assert.Single(tree.Children);
        var wait = _analysis.Analyze(tree)[MaySuspend.Id];
        Assert.Equal(Answer.Unknown, wait.Effective);
        Assert.Contains(wait.Evidence, item => item.Fact.Reason.Contains("execution relationship"));
    }

    [Fact]
    public void Duplicate_characteristic_identity_is_rejected() =>
        Assert.Throws<ArgumentException>(() => new CompositionCatalog().Define<MaySuspend>().Define<MaySuspend>());
}
