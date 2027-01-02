using Elsa.Workflows.Design.Composition.Partner;
using Elsa.Activities;
using Elsa.Activities.DispatchWorkflow.Runtime.Activities;
using Elsa.Activities.Primitives.Activities;
using Elsa.Activities.Scheduling.Activities;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Design.Composition.Tests.Example;
using If = Elsa.Activities.If.Activities.If;
using Sequence = Elsa.Activities.Sequence.Activities.Sequence;

namespace Elsa.Workflows.Design.Composition.Tests;

public sealed class RegisteredHostTests
{
    private static RegisteredHost StrictHost() => new(services =>
        services.AddActivityComposition(options =>
            options.Require<Sequence, MaySuspend>(Sequence.ActivitiesSlotName, false)));

    [Theory]
    [InlineData(true, Answer.Yes)]
    [InlineData(false, Answer.No)]
    [InlineData(null, Answer.Yes)]
    public async Task Registered_contracts_drive_inspection_and_the_draft_event(bool? condition, Answer expected)
    {
        using var host = StrictHost();
        await host.ReconcileAsync();
        var timer = host.Bind<Delay>(Leaf("timer", ""));
        var write = host.Bind<WriteLine>(Leaf("log", ""));
        var check = host.Bind<If>(Branch(timer, write, condition));
        var root = host.Bind<Sequence>(Steps(check));
        var result = await host.Inspector.InspectAsync(root);
        Assert.Equal(expected, result.Results[MaySuspend.Id].Effective);
        var errors = await host.ValidateAsync(root);
        if (expected == Answer.No) Assert.Empty(errors);
        else
        {
            var error = Assert.Single(errors);
            Assert.Equal("Composition/Violation/elsa.may-suspend", error.Type);
            Assert.Equal("check", error.Path);
            Assert.Contains("steps/Sequence.Activities/check/If.Then/timer", error.Message);
        }
        Assert.Empty(await host.ValidateAsync(timer));
    }

    [Theory]
    [InlineData(false, Answer.No)]
    [InlineData(true, Answer.Yes)]
    [InlineData(null, Answer.Yes)]
    public async Task Registered_dispatch_reads_its_own_occurrence(bool? wait, Answer expected)
    {
        using var host = StrictHost();
        await host.ReconcileAsync();
        var input = wait.HasValue ? Input("WaitForCompletion", wait.Value) : Input("WaitForCompletion", "flag", "Input");
        var node = host.Bind<DispatchWorkflow>(Leaf("dispatch", "", Input("WorkflowDefinitionId", "child"), input));
        var report = await host.Inspector.InspectAsync(node);
        Assert.Equal(expected, report.Results[MaySuspend.Id].Effective);
    }

    [Theory]
    [InlineData("source")]
    [InlineData("hash")]
    [InlineData("descriptor")]
    [InlineData("version")]
    public async Task Changed_or_unrelated_rows_cannot_supply_a_negative_guarantee(string change)
    {
        using var host = StrictHost();
        await host.ReconcileAsync();
        var write = host.Bind<WriteLine>(Leaf("write", ""));
        host.Replace(write.ActivityVersionId, version => change switch
        {
            "source" => version with { SourceId = "other" },
            "hash" => version with { Hash = "stale" },
            "descriptor" => version with { ConsumerKey = "other" },
            "version" => version with { Version = "0.0.1" },
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        });
        var result = await host.Inspector.InspectAsync(write);
        Assert.Equal(Answer.Unknown, result.Results[MaySuspend.Id].Effective);
        var error = Assert.Single(await host.ValidateAsync(host.Bind<Sequence>(Steps(write))));
        Assert.Equal("Composition/Unknown/elsa.may-suspend", error.Type);
    }

    [Fact]
    public async Task Swapping_an_existing_structure_cannot_bypass_a_slot_rule()
    {
        using var host = StrictHost();
        await host.ReconcileAsync();
        var wrong = host.Bind<Sequence>(Branch(host.Bind<Delay>(Leaf("timer", ""))));
        Assert.Equal("Composition/Incomplete", Assert.Single(await host.ValidateAsync(wrong)).Type);
    }

    [Fact]
    public void Hosts_opt_in_and_repeated_registration_adds_only_one_validator()
    {
        using var plain = new RegisteredHost(_ => { });
        Assert.Null(plain.Services.GetService<IActivityComposition>());
        using var host = new RegisteredHost(services => services.AddActivityComposition().AddActivityComposition());
        var original = plain.Services.GetServices<IDraftValidator>().Select(validator => validator.GetType()).ToArray();
        var validators = host.Services.GetServices<IDraftValidator>().Select(validator => validator.GetType()).ToArray();
        Assert.Equal(original.Length + 1, validators.Length);
        Assert.Subset(validators.ToHashSet(), original.ToHashSet());
    }

    [Theory]
    [InlineData(false, Answer.Unknown)]
    [InlineData(true, Answer.Yes)]
    public async Task Partner_characteristic_and_disputes_flow_through_registered_validation(bool select, Answer expected)
    {
        var activity = ActivityVersionKey.For<NeverActivate>();
        using var host = new RegisteredHost(services => services.AddActivity<NeverActivate>()
            .AddActivityComposition(options =>
            {
                options.Define<SupportsPreview>()
                    .Trust("Acme", new Declarations().For<SupportsPreview>(activity, true, "Preview available."))
                    .Trust("Contoso", new Declarations().For<SupportsPreview>(activity, false, "Cannot preview."))
                    .Require<Sequence, SupportsPreview>(Sequence.ActivitiesSlotName, true);
                if (select) options.Select<SupportsPreview>(activity, "Acme");
            }));
        await host.ReconcileAsync();
        var child = host.Bind<NeverActivate>(Leaf("external", ""));
        var report = await host.Inspector.InspectAsync(child);
        var assessment = report.Results[new SupportsPreview().Key];
        Assert.Equal(expected, assessment.Effective);
        Assert.Equal(!select, assessment.HasConflict);
        var errors = await host.ValidateAsync(host.Bind<Sequence>(Steps(child)));
        if (select) Assert.Empty(errors);
        else
        {
            var error = Assert.Single(errors);
            Assert.Equal("Composition/Conflict/partner.supports-preview", error.Type);
            Assert.Contains("Acme reports Yes", error.Message);
            Assert.Contains("Contoso reports No", error.Message);
        }
    }

    [Fact]
    public async Task Overlapping_slot_checks_evaluate_each_participating_occurrence_once_per_pass()
    {
        var evaluations = 0;
        var preview = new Declarations()
            .For<SupportsPreview>(ActivityVersionKey.For<Sequence>(), true, "Can sequence.")
            .For<SupportsPreview>(ActivityVersionKey.For<WriteLine>(), _ =>
            {
                evaluations++;
                return new(Answer.Yes, "Local console.");
            });
        using var host = new RegisteredHost(services => services.AddActivityComposition(options =>
            options.Define<SupportsPreview>().Trust("Partner", preview)
                .Require<Sequence, SupportsPreview>(Sequence.ActivitiesSlotName, true)
                .Require<Sequence, MaySuspend>(Sequence.ActivitiesSlotName, false)));
        await host.ReconcileAsync();
        var nested = host.Bind<Sequence>(Steps(host.Bind<WriteLine>(Leaf("log", ""))));
        var root = host.Bind<Sequence>(Steps(nested) with { NodeId = "root" });
        Assert.Empty(await host.ValidateAsync(root));
        Assert.Equal(1, evaluations);
        Assert.Empty(await host.ValidateAsync(root));
        Assert.Equal(2, evaluations);
    }

    [Fact]
    public async Task A_trusted_package_cannot_replace_the_registered_timer_contract()
    {
        using var host = new RegisteredHost(services => services.AddActivityComposition(options =>
            options.Trust("External", new Declarations().For<MaySuspend>(ActivityVersionKey.For<Delay>(),
                _ => throw new InvalidOperationException("Rejected callback ran.")))));
        await host.ReconcileAsync();
        var timer = host.Bind<Delay>(Leaf("timer", ""));
        var result = await host.Inspector.InspectAsync(timer);
        Assert.Equal(Answer.Yes, result.Results[MaySuspend.Id].Effective);
        Assert.Equal("External", Assert.Single(host.Inspector.Rejected).Provider);
    }

    [Fact]
    public void A_matching_partner_declaration_cannot_keep_a_removed_version_selected()
    {
        var removed = ActivityVersionKey.For<WriteLine>() with { Version = "0.0.1" };
        using var host = new RegisteredHost(services => services.AddActivityComposition(options =>
            options.Define<SupportsPreview>()
                .Trust("Partner", new Declarations().For<SupportsPreview>(removed, true, "Old version."))
                .Select<SupportsPreview>(removed, "Partner")));
        var error = Assert.Throws<InvalidOperationException>(() => host.Inspector);
        Assert.Contains($"{removed.TypeKey}@{removed.Version}", error.Message);
    }

    [Fact]
    public void A_typo_in_a_required_slot_cannot_disable_validation()
    {
        using var host = new RegisteredHost(services =>
            services.AddActivityComposition(options => options.Require<Sequence, MaySuspend>("missing", false)));
        Assert.Throws<InvalidOperationException>(() => host.Inspector);
    }

    [Fact]
    public async Task Inspection_does_not_activate_the_activity()
    {
        using var host = new RegisteredHost(services => services.AddActivity<NeverActivate>().AddActivityComposition());
        await host.ReconcileAsync();
        var result = await host.Inspector.InspectAsync(host.Bind<NeverActivate>(Leaf("custom", "")));
        Assert.Equal(Answer.No, result.Results[MaySuspend.Id].Effective);
    }

    [Activity("Example.NeverActivate")]
    [Characteristic<MaySuspend>(false, "Inline computation.")]
    private sealed class NeverActivate : Activity<ActivityUnit>
    {
        public NeverActivate() => throw new InvalidOperationException("Activity was constructed.");
        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            throw new InvalidOperationException("Activity was executed.");
    }
}
