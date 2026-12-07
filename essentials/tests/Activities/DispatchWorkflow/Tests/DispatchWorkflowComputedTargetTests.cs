using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Activities.DispatchWorkflow.Runtime.Services;
using Elsa.Testing;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Checkpoints;
using Elsa.Workflows.Runtime.Services.Incidents;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Activities.DispatchWorkflow.Tests;

/// <summary>
/// Spec 1255: a <c>DispatchWorkflow</c> whose target is an expression resolves the workflow when the step runs. The
/// parent in these tests reads its target from its workflow input <c>target</c>.
/// </summary>
public sealed class DispatchWorkflowComputedTargetTests
{
    private const string ParentTenant = "tenant-42";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Computed_target_starts_the_workflow_published_when_the_step_runs(bool waitForCompletion)
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();

        var run = await fixture.StartParentAsync(
            caseId: $"computed-{waitForCompletion}",
            parentWorkflowExecutionId: $"parent-computed-{waitForCompletion}",
            parentCorrelationId: "correlation-parent",
            waitForCompletion: waitForCompletion,
            computedTarget: new($"  {DispatchWorkflowRuntimeTestFixture.ChildIdentity.DefinitionId} "));

        // FR-006: the record committed with the step names the exact executable and the publication it came from.
        Assert.Equal(DispatchWorkflowRuntimeTestFixture.ChildIdentity, run.Dispatch.ChildExecutable);
        Assert.Equal("source-child", run.Dispatch.ChildSource.SourceReferenceId);
        Assert.Equal(ParentTenant, run.Dispatch.TenantId);

        await fixture.SweepAsync();
        if (waitForCompletion)
            await fixture.SweepAsync();

        var child = Assert.IsType<WorkflowExecutionState>(await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId));
        Assert.Equal(WorkflowExecutionStatus.Completed, child.Status);
        Assert.Equal(DispatchWorkflowRuntimeTestFixture.ChildIdentity.ArtifactId, child.PinnedExecutable.ArtifactId);
        Assert.Equal(ParentTenant, child.TenantId);
        Assert.Single(fixture.ChildProbe.Observations);
        Assert.Equal(
            WorkflowExecutionStatus.Completed,
            (await fixture.FindWorkflowAsync(run.Start.WorkflowExecutionId))?.Status);
    }

    [Fact]
    public async Task Computed_target_takes_the_version_published_after_the_parent_was_published()
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();

        // The parent's executable exists before the child is replaced; a literal target would still name version 1.
        var run = await fixture.StartParentAsync(
            caseId: "computed-republished",
            parentWorkflowExecutionId: "parent-computed-republished",
            parentCorrelationId: "correlation-parent",
            beforeStart: async () =>
            {
                await fixture.ReplaceChildPublicationAsync();
                fixture.AdvanceTime(TimeSpan.FromMinutes(2));
            },
            computedTarget: new(DispatchWorkflowRuntimeTestFixture.ChildIdentity.DefinitionId));

        Assert.Equal("artifact-child-replacement", run.Dispatch.ChildExecutable.ArtifactId);
        Assert.Equal("source-child-replacement", run.Dispatch.ChildSource.SourceReferenceId);

        await fixture.SweepAsync();
        var child = Assert.IsType<WorkflowExecutionState>(await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId));
        Assert.Equal("artifact-child-replacement", child.PinnedExecutable.ArtifactId);
    }

    [Fact]
    public async Task Computed_target_may_be_a_workflow_published_in_the_parents_own_tenant()
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var target = await fixture.PublishTargetAsync("acme-handle-order", tenantId: ParentTenant);

        var run = await fixture.StartParentAsync(
            caseId: "computed-own-tenant",
            parentWorkflowExecutionId: "parent-computed-own-tenant",
            parentCorrelationId: "correlation-parent",
            computedTarget: new("acme-handle-order"));

        Assert.Equal(target, run.Dispatch.ChildExecutable);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("other-tenant")]
    [InlineData("retired")]
    [InlineData("ambiguous")]
    [InlineData("republish-needed")]
    [InlineData("blank")]
    public async Task Computed_target_that_is_not_eligible_faults_the_step_and_stages_nothing(string scenario)
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        const string id = "acme-handle-order";
        object? value = id;
        string reason;
        switch (scenario)
        {
            case "unknown":
                reason = DispatchWorkflowDiagnostics.NotPublishedReason;
                break;
            case "other-tenant":
                await fixture.PublishTargetAsync(id, tenantId: "tenant-other");
                reason = DispatchWorkflowDiagnostics.NotPublishedReason;
                break;
            case "retired":
                await fixture.PublishTargetAsync(id, tenantId: ParentTenant);
                await fixture.RetireTargetAsync(id);
                fixture.AdvanceTime(TimeSpan.FromSeconds(1));
                reason = DispatchWorkflowDiagnostics.NotPublishedReason;
                break;
            case "ambiguous":
                await fixture.PublishTargetAsync(id, tenantId: ParentTenant, version: "1.0.0", slotId: "slot-a");
                await fixture.PublishTargetAsync(id, tenantId: ParentTenant, version: "2.0.0", slotId: "slot-b");
                reason = DispatchWorkflowDiagnostics.AmbiguousReason;
                break;
            case "republish-needed":
                await fixture.PublishTargetAsync(id, tenantId: ParentTenant, withInputContract: false);
                reason = DispatchWorkflowDiagnostics.RepublishNeededReason;
                break;
            default:
                value = "   ";
                reason = DispatchWorkflowDiagnostics.NoIdReason;
                break;
        }

        var parentId = $"parent-not-eligible-{scenario}";
        var activity = await fixture.StartComputedParentExpectingFaultAsync($"not-eligible-{scenario}", parentId, new(value));

        Assert.Equal(ActivityExecutionStatus.Faulted, activity.Status);
        var fault = Assert.IsType<NormalizedActivityFault>(activity.Fault);
        Assert.Equal(DispatchWorkflowDiagnostics.TargetNotEligibleCode, fault.Code);
        Assert.Contains($"(reason: {reason})", fault.Message, StringComparison.Ordinal);
        if (reason != DispatchWorkflowDiagnostics.NoIdReason)
            Assert.Contains($"'{id}'", fault.Message, StringComparison.Ordinal);

        // FR-008: nothing is staged, so there is no dispatch record, no start intent and no child.
        Assert.Empty(await fixture.ListDispatchesAsync(parentId));
        Assert.Empty(fixture.ChildProbe.Observations);
        Assert.DoesNotContain(fixture.Checkpoints.Commits, commit =>
            commit.PostCommitIntents.Any(intent => intent.Kind == DispatchWorkflowConstants.StartChildIntentKind));
        Assert.DoesNotContain(fixture.Actors.Envelopes, envelope =>
            envelope.WorkflowExecutionId != parentId && envelope.Command.Kind == WorkflowExecutionCommandKind.Start);
    }

    [Theory]
    [InlineData(null, "SchedulerWorkPoisoned")]
    [InlineData(42, "ActivityConstructionFailed")]
    public async Task Computed_target_that_is_null_or_not_text_is_refused_by_the_input_contract_before_the_step_runs(
        object? value, string failureType)
    {
        // The target is a required text input, so the value model refuses a null (VF-ACT-004) or a value of another type
        // before the activity runs, as it does for every required input. Nothing is staged either way.
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var parentId = $"parent-refused-{value ?? "null"}";

        var activity = await fixture.StartComputedParentExpectingFaultAsync($"refused-{value ?? "null"}", parentId, new(value));

        Assert.NotEqual(ActivityExecutionStatus.Completed, activity.Status);
        var incident = Assert.Single(await fixture.ListIncidentsAsync(parentId));
        Assert.Equal(failureType, incident.FailureType);
        if (value is null)
            Assert.Contains("VF-ACT-004: Input 'WorkflowDefinitionId'", incident.Message, StringComparison.Ordinal);
        Assert.Empty(await fixture.ListDispatchesAsync(parentId));
        Assert.Empty(fixture.ChildProbe.Observations);
    }

    [Fact]
    public void Not_published_reads_the_same_whatever_the_cause_and_a_long_id_is_cut()
    {
        // FR-008: one text for an unknown id, an unpublished workflow and one published only in another tenant. The
        // theory above reaches each cause through the same refusal; this pins that the text depends on nothing else.
        var first = DispatchTargetFaults.NotEligible(DispatchTargetRefusal.NotPublished, "acme-handle-order");
        var second = DispatchTargetFaults.NotEligible(DispatchTargetRefusal.NotPublished, "acme-handle-order");
        Assert.Equal(first.Message, second.Message);

        var longId = new string('a', DispatchWorkflowDiagnostics.MaximumTargetIdLength + 50);
        var cut = DispatchTargetFaults.NotEligible(DispatchTargetRefusal.NotPublished, longId);
        Assert.Contains($"'{new string('a', DispatchWorkflowDiagnostics.MaximumTargetIdLength)}…'", cut.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(longId, cut.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Chosen_version_replaced_before_the_child_starts_ends_as_dispatch_failed_and_starts_no_other_version(
        bool waitForCompletion)
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var run = await fixture.StartParentAsync(
            caseId: $"computed-replaced-{waitForCompletion}",
            parentWorkflowExecutionId: $"parent-computed-replaced-{waitForCompletion}",
            parentCorrelationId: "correlation-parent",
            waitForCompletion: waitForCompletion,
            computedTarget: new(DispatchWorkflowRuntimeTestFixture.ChildIdentity.DefinitionId));
        Assert.Equal(DispatchWorkflowRuntimeTestFixture.ChildIdentity, run.Dispatch.ChildExecutable);

        // The step has committed version 1; version 4 replaces it before the child start is delivered (FR-007).
        await fixture.ReplaceChildPublicationAsync();
        fixture.AdvanceTime(TimeSpan.FromMinutes(2));

        await using var scope = fixture.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IPersistenceAccessContextBinder>().Bind(
            PersistenceAccessContext.Scoped(new PersistenceScope(run.Dispatch.TenantId!)));
        var timeProvider = fixture.Services.GetRequiredService<TimeProvider>();
        var outboxStore = scope.ServiceProvider.GetRequiredService<IRuntimePostCommitOutboxStore>();
        var dispatchStore = scope.ServiceProvider.GetRequiredService<IWorkflowDispatchStore>();
        var processor = new RuntimePostCommitOutboxProcessor(
            outboxStore,
            new HandlerIntentDispatcher(new ChildStartExecutor(
                scope.ServiceProvider.GetRequiredService<IWorkflowStartDispatcher>(), dispatchStore, timeProvider)),
            timeProvider,
            DefaultRuntimeFaultCapturePolicy.CreateDefault(),
            dispatchStore,
            [new WorkflowDispatchDeliveryFailureProjector(dispatchStore)],
            logger: null);

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            var result = await processor.ProcessAsync(new RuntimePostCommitOutboxProcessRequest(
                10,
                intentKind: DispatchWorkflowConstants.StartChildIntentKind));
            Assert.Equal(
                attempt < 4 ? RuntimePostCommitOutboxStatus.FailedRetryable : RuntimePostCommitOutboxStatus.FailedFinal,
                Assert.Single(result.Items).RequestedDeliveryResultStatus);
            if (attempt < 4)
                fixture.AdvanceTime(TimeSpan.FromSeconds(1));
        }

        var failed = Assert.IsType<WorkflowDispatchRecord>(await dispatchStore.FindAsync(run.Dispatch.DispatchId));
        Assert.Equal(WorkflowDispatchStatus.DispatchFailed, failed.Status);
        Assert.Equal(DispatchWorkflowRuntimeTestFixture.ChildIdentity, failed.ChildExecutable);
        Assert.Null(await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId));
        Assert.Empty(fixture.ChildProbe.Observations);
        Assert.DoesNotContain(fixture.Actors.Envelopes, envelope =>
            envelope.WorkflowExecutionId != run.Start.WorkflowExecutionId &&
            envelope.Command.Kind == WorkflowExecutionCommandKind.Start);

        if (!waitForCompletion)
            return;

        // An awaited parent takes the DispatchFailed outcome.
        await fixture.SweepAsync();
        Assert.Equal(WorkflowExecutionStatus.Completed, (await fixture.FindWorkflowAsync(run.Start.WorkflowExecutionId))?.Status);
        Assert.Empty(fixture.ChildProbe.Observations);
    }

    private sealed class HandlerIntentDispatcher(ChildStartExecutor handler) : IRuntimePostCommitIntentDispatcher
    {
        public ValueTask DispatchAsync(RuntimePostCommitIntent intent, CancellationToken cancellationToken = default) =>
            handler.HandleAsync(intent, cancellationToken);
    }
}
