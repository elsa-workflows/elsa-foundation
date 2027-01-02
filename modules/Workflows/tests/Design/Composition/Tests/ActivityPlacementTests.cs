using Elsa.Activities.DispatchWorkflow.Runtime.Activities;
using Elsa.Activities.Primitives.Activities;
using Elsa.Activities.Scheduling.Activities;
using Elsa.Workflows.Design.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Elsa.Workflows.Design.Composition.Partner;
using Xunit;
using static Elsa.Workflows.Design.Composition.Tests.Example;
using If = Elsa.Activities.If.Activities.If;
using Sequence = Elsa.Activities.Sequence.Activities.Sequence;

namespace Elsa.Workflows.Design.Composition.Tests;

public sealed class ActivityPlacementTests
{
    private static RegisteredHost StrictHost() => new(services => services.AddActivityComposition(options =>
        options.Require<Sequence, MaySuspend>(Sequence.ActivitiesSlotName, false)));

    [Fact]
    public async Task One_request_compares_templates_and_the_configured_occurrence_with_real_draft_validation()
    {
        using var host = StrictHost();
        await host.ReconcileAsync();
        var wait = host.Bind<DispatchWorkflow>(Leaf("waiting", "", Input("WaitForCompletion", true)));
        var candidates = new[] { host.Bind<WriteLine>(Leaf("log", "")), host.Bind<Delay>(Leaf("timer", "")),
            host.Bind<DispatchWorkflow>(Leaf("dispatch", "")), wait, Leaf("unknown", "missing") };
        var placement = host.Services.GetRequiredService<IActivityPlacement>();
        var report = await placement.EvaluateAsync([new(host.Bind<Sequence>(Steps()), "activities")], candidates);
        Assert.Equal(["Available", "Violation", "Configurable", "Violation", "Unknown"], report.Decisions.Select(d => d.Status));
        Assert.Contains("Wait for Completion", report.Decisions[2].Reason);
        Assert.Equal(5, report.Filters.Count);
        foreach (var (candidate, decision) in candidates.Zip(report.Decisions))
        {
            var errors = await host.ValidateAsync(host.Bind<Sequence>(Steps(candidate)));
            Assert.Equal(decision.Status is "Available" or "Configurable", errors.Count == 0);
            if (errors.Count != 0) Assert.Contains(decision.Reason!, Assert.Single(errors).Message);
        }
    }

    [Theory]
    [InlineData(true, "Violation")]
    [InlineData(false, "Available")]
    public async Task Enclosing_rules_follow_participating_branches(bool condition, string status)
    {
        using var host = StrictHost();
        await host.ReconcileAsync();
        var timer = host.Bind<Delay>(Leaf("timer", ""));
        var branch = host.Bind<If>(Branch(timer, null, condition));
        var root = host.Bind<Sequence>(Steps(branch));
        var placement = host.Services.GetRequiredService<IActivityPlacement>();
        var result = await placement.EvaluateAsync([new(root, "activities"), new(branch, "then")], [timer]);
        Assert.Equal(status, Assert.Single(result.Decisions).Status);
        Assert.Equal(condition, (await host.ValidateAsync(root)).Any());
    }

    [Fact]
    public async Task Replay_and_effects_are_independent_and_dispatch_does_not_inspect_the_child_run()
    {
        using var host = StrictHost();
        await host.ReconcileAsync();
        var log = host.Bind<WriteLine>(Leaf("log", ""));
        var dispatch = host.Bind<DispatchWorkflow>(Leaf("dispatch", ""));
        var root = host.Bind<Sequence>(Steps(log, dispatch));
        var results = await host.Inspector.InspectAsync(root);
        Assert.Equal(Answer.Yes, results.Children[0].Results[new ReplaySafe().Key].Effective);
        Assert.Equal(Answer.Yes, results.Results[new MayHaveExternalEffects().Key].Effective);
        Assert.Equal(Answer.No, results.Results[new ReplaySafe().Key].Effective);
        Assert.Equal(Answer.Yes, results.Results[new MayStartWorkflow().Key].Effective);
        Assert.Equal(Answer.No, results.Results[new MayRunInBackground().Key].Effective);
    }

    [Fact]
    public async Task A_partner_definition_supplies_a_filter_and_a_hard_rule_without_picker_code()
    {
        using var host = new RegisteredHost(services => services.AddActivityComposition(options =>
            options.Define<SupportsPreview>().Trust("Partner", new Declarations()
                    .For<SupportsPreview>(ActivityVersionKey.For<Delay>(), false, "No virtual clock."))
                .Require<Sequence, SupportsPreview>(Sequence.ActivitiesSlotName, true)));
        await host.ReconcileAsync();
        var timer = host.Bind<Delay>(Leaf("timer", ""));
        var root = host.Bind<Sequence>(Steps(timer));
        var result = await host.Services.GetRequiredService<IActivityPlacement>()
            .EvaluateAsync([new(root, "activities")], [timer]);
        Assert.Contains(result.Filters, f => f.Key == "partner.supports-preview");
        Assert.Equal("No virtual clock.", Assert.Single(result.Decisions).Reason);
        Assert.Contains("No virtual clock.", Assert.Single(await host.ValidateAsync(root)).Message);
    }
}
