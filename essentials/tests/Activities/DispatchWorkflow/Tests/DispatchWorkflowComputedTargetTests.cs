using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Activities.DispatchWorkflow.Runtime.Services;
using Elsa.Testing;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Checkpoints;
using Elsa.Workflows.Runtime.Services.Incidents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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

        // FR-007: the record committed with the step names the exact executable and the publication it came from.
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

    [Fact]
    public async Task Awaited_dispatch_with_a_target_that_is_not_eligible_faults_at_once_and_does_not_wait()
    {
        // FR-013: the fault comes before the wait, so no bookmark is created.
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        const string parentId = "parent-not-eligible-awaited";

        var activity = await fixture.StartComputedParentExpectingFaultAsync(
            "not-eligible-awaited", parentId, new("acme-handle-order"), waitForCompletion: true);

        Assert.Equal(ActivityExecutionStatus.Faulted, activity.Status);
        Assert.Equal(DispatchWorkflowDiagnostics.TargetNotEligibleCode, Assert.IsType<NormalizedActivityFault>(activity.Fault).Code);
        Assert.Empty(fixture.BookmarkObserver.Created);
        Assert.Empty(await fixture.ListDispatchesAsync(parentId));
    }

    [Fact]
    public async Task Publication_whose_executable_the_store_does_not_hold_is_a_store_defect_not_a_fault_of_the_step()
    {
        // The reference is live and names an executable that is not there. That is not something the author can
        // correct, so the step does not report it as a target that is not eligible.
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        await fixture.PublishTargetAsync("acme-handle-order", tenantId: ParentTenant, withExecutable: false);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await fixture.StartParentAsync(
                "computed-missing-executable",
                "parent-computed-missing-executable",
                "correlation-parent",
                computedTarget: new("acme-handle-order")));

        Assert.Contains("unavailable or inconsistent", exception.Message, StringComparison.Ordinal);
        Assert.Empty(await fixture.ListDispatchesAsync("parent-computed-missing-executable"));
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
    public async Task Publication_in_the_parents_tenant_beside_one_without_a_tenant_is_ambiguous()
    {
        // FR-004: the fixture's child is published without a tenant, so it counts in every tenant. A second live
        // publication of the same definition in the parent's tenant leaves two executables to choose from.
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var id = DispatchWorkflowRuntimeTestFixture.ChildIdentity.DefinitionId;
        await fixture.PublishTargetAsync(id, tenantId: ParentTenant, version: "9.0.0", slotId: "slot-tenant");

        var activity = await fixture.StartComputedParentExpectingFaultAsync("ambiguous-tenantless", "parent-ambiguous-tenantless", new(id));

        var fault = Assert.IsType<NormalizedActivityFault>(activity.Fault);
        Assert.Equal(DispatchWorkflowDiagnostics.TargetNotEligibleCode, fault.Code);
        Assert.Contains($"(reason: {DispatchWorkflowDiagnostics.AmbiguousReason})", fault.Message, StringComparison.Ordinal);
        Assert.Empty(await fixture.ListDispatchesAsync("parent-ambiguous-tenantless"));
    }

    [Fact]
    public async Task Input_the_chosen_workflow_does_not_declare_is_refused_when_the_step_runs()
    {
        // FR-006: publication checked nothing, so the inputs are checked against the chosen executable's contract here,
        // by the check a literal target's inputs get at run time. The value is not in the message.
        const string rejectedValue = "runtime-secret";
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await fixture.StartParentAsync(
                "computed-invalid-input",
                "parent-computed-invalid-input",
                "correlation-parent",
                dispatchInputs: new Dictionary<string, object?> { ["unknown"] = rejectedValue },
                computedTarget: new(DispatchWorkflowRuntimeTestFixture.ChildIdentity.DefinitionId)));

        Assert.Contains("not declared", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(rejectedValue, exception.Message, StringComparison.Ordinal);
        Assert.Empty(await fixture.ListDispatchesAsync("parent-computed-invalid-input"));
    }

    [Fact]
    public async Task Nesting_limit_bounds_a_dispatch_through_a_computed_target()
    {
        // FR-011: publication has no cycle check for a computed target, so the run-time limit is the bound.
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await fixture.StartParentAsync(
                "computed-over-depth",
                "parent-computed-over-depth",
                "correlation-parent",
                dispatchNestingDepth: 32,
                computedTarget: new(DispatchWorkflowRuntimeTestFixture.ChildIdentity.DefinitionId)));

        Assert.Contains("nesting depth 33", exception.Message, StringComparison.Ordinal);
        Assert.Empty(await fixture.ListDispatchesAsync("parent-computed-over-depth"));
        Assert.Empty(fixture.ChildProbe.Observations);
    }

    [Fact]
    public async Task Replayed_step_commit_keeps_one_dispatch_on_the_recorded_executable()
    {
        // SC-005: the step's commit is delivered a second time. The record is not resolved again: one dispatch, one
        // child, on the executable the step recorded.
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        const string parentId = "parent-computed-replay";
        var run = await fixture.StartParentAsync(
            caseId: "computed-replay",
            parentWorkflowExecutionId: parentId,
            parentCorrelationId: "correlation-parent",
            computedTarget: new(DispatchWorkflowRuntimeTestFixture.ChildIdentity.DefinitionId));

        await fixture.ReplayAsync(run.CompletionCommit);

        var persisted = Assert.Single(await fixture.ListDispatchesAsync(parentId));
        Assert.Equal(run.Identity.DispatchId, persisted.DispatchId);
        Assert.Equal(DispatchWorkflowRuntimeTestFixture.ChildIdentity, persisted.ChildExecutable);

        await fixture.SweepAsync();
        var child = Assert.IsType<WorkflowExecutionState>(await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId));
        Assert.Equal(DispatchWorkflowRuntimeTestFixture.ChildIdentity.ArtifactId, child.PinnedExecutable.ArtifactId);
        Assert.Single(fixture.ChildProbe.Observations);
    }

    [Fact]
    public async Task Host_start_policy_still_decides_a_start_under_the_committed_dispatch_authority()
    {
        // FR-007: the record authorizes which executable starts; whether a start is allowed at all stays the host's.
        var policy = new DenyCommittedDispatchStarts();
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync(configureServices: services =>
            services.Replace(ServiceDescriptor.Singleton<IWorkflowExecutableStartPolicy>(policy)));
        var run = await fixture.StartParentAsync(
            caseId: "computed-denied",
            parentWorkflowExecutionId: "parent-computed-denied",
            parentCorrelationId: "correlation-parent",
            computedTarget: new(DispatchWorkflowRuntimeTestFixture.ChildIdentity.DefinitionId));

        await fixture.SweepAsync();

        Assert.True(policy.Denied >= 1);
        Assert.Null(await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId));
        Assert.Empty(fixture.ChildProbe.Observations);
    }

    [Fact]
    public void A_long_id_is_cut_in_the_fault_message()
    {
        // FR-008. The not-eligible theory above shows that an unknown id, a retired workflow and one published only in
        // another tenant give the same reason and text.
        var longId = new string('a', DispatchWorkflowDiagnostics.MaximumTargetIdLength + 50);
        var cut = DispatchTargetFaults.NotEligible(DispatchTargetRefusal.NotPublished, longId);
        Assert.Contains($"'{new string('a', DispatchWorkflowDiagnostics.MaximumTargetIdLength)}…'", cut.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(longId, cut.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task Chosen_version_replaced_or_retired_before_the_child_starts_still_starts_and_no_other_version_does(
        bool waitForCompletion, bool replace)
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var run = await fixture.StartParentAsync(
            caseId: $"computed-replaced-{waitForCompletion}-{replace}",
            parentWorkflowExecutionId: $"parent-computed-replaced-{waitForCompletion}-{replace}",
            parentCorrelationId: "correlation-parent",
            waitForCompletion: waitForCompletion,
            computedTarget: new(DispatchWorkflowRuntimeTestFixture.ChildIdentity.DefinitionId));
        Assert.Equal(DispatchWorkflowRuntimeTestFixture.ChildIdentity, run.Dispatch.ChildExecutable);
        Assert.Equal("true", run.Dispatch.Metadata[RuntimeMetadataKeys.DispatchTargetResolvedAtRunTime]);

        // The step has committed version 1. Before the child start is delivered its publication is replaced by a later
        // version, or retired (FR-007). The committed record authorizes the start of version 1 all the same.
        await fixture.ReplaceOrUnpublishChildAsync(replace);
        fixture.AdvanceTime(TimeSpan.FromMinutes(2));

        await fixture.SweepAsync();
        if (waitForCompletion)
            await fixture.SweepAsync();

        var child = Assert.IsType<WorkflowExecutionState>(await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId));
        Assert.Equal(WorkflowExecutionStatus.Completed, child.Status);
        Assert.Equal(DispatchWorkflowRuntimeTestFixture.ChildIdentity.ArtifactId, child.PinnedExecutable.ArtifactId);
        // The child keeps the publication the step chose as its provenance.
        Assert.Equal("source-child", child.PinnedSource?.SourceReferenceId);
        Assert.Single(fixture.ChildProbe.Observations);
        Assert.Single(fixture.Actors.Envelopes, envelope =>
            envelope.WorkflowExecutionId != run.Start.WorkflowExecutionId &&
            envelope.Command.Kind == WorkflowExecutionCommandKind.Start);
        Assert.Equal(
            WorkflowExecutionStatus.Completed,
            (await fixture.FindWorkflowAsync(run.Start.WorkflowExecutionId))?.Status);
    }

    [Fact]
    public async Task Literal_target_dispatch_record_carries_no_run_time_marker()
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();

        var run = await fixture.StartParentAsync(
            caseId: "literal-no-marker",
            parentWorkflowExecutionId: "parent-literal-no-marker",
            parentCorrelationId: "correlation-parent");

        Assert.False(run.Dispatch.Metadata.ContainsKey(RuntimeMetadataKeys.DispatchTargetResolvedAtRunTime));
    }

    private sealed class DenyCommittedDispatchStarts : IWorkflowExecutableStartPolicy
    {
        public int Denied { get; private set; }
        public bool Enabled { get; set; } = true;

        public ValueTask<WorkflowExecutableStartDecision> EvaluateAsync(
            WorkflowExecutableStartPolicyContext context, CancellationToken cancellationToken = default)
        {
            if (!Enabled || context.AuthorityKind != WorkflowExecutableStartAuthorityKind.CommittedDispatch)
                return ValueTask.FromResult(WorkflowExecutableStartDecision.Allow());
            Denied++;
            return ValueTask.FromResult(WorkflowExecutableStartDecision.Deny("acme-denied", "The host denies this start."));
        }
    }

    [Theory]
    [InlineData("pinned-target", "committed-dispatch-target-not-resolved-at-run-time")]
    [InlineData("unknown-child", "committed-dispatch-not-found")]
    [InlineData("other-correlation", "committed-dispatch-not-found")]
    [InlineData("ended", "committed-dispatch-ended")]
    public async Task Committed_dispatch_authority_is_refused_without_the_exact_live_record(string scenario, string reasonCode)
    {
        // FR-007: the authority is the record's alone. A record of a target pinned at publication, no record for this
        // child, a record of another start context and a record that has ended without a child authorize nothing.
        var policy = new DenyCommittedDispatchStarts { Enabled = scenario == "ended" };
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync(configureServices: services =>
            services.Replace(ServiceDescriptor.Singleton<IWorkflowExecutableStartPolicy>(policy)));
        var run = await fixture.StartParentAsync(
            caseId: $"authority-{scenario}",
            parentWorkflowExecutionId: $"parent-authority-{scenario}",
            parentCorrelationId: "correlation-parent",
            computedTarget: scenario == "pinned-target" ? null : new(DispatchWorkflowRuntimeTestFixture.ChildIdentity.DefinitionId));
        if (scenario == "ended")
        {
            // The host denies the child start until its delivery is given up, which ends the dispatch with no child.
            for (var attempt = 0; attempt < 6; attempt++)
            {
                await fixture.SweepAsync();
                fixture.AdvanceTime(TimeSpan.FromMinutes(1));
            }

            policy.Enabled = false;
            Assert.Null(await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId));
        }

        await using var scope = fixture.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IPersistenceAccessContextBinder>().Bind(
            PersistenceAccessContext.Scoped(new PersistenceScope(run.Dispatch.TenantId!)));
        var dispatchStore = scope.ServiceProvider.GetRequiredService<IWorkflowDispatchStore>();
        var dispatch = Assert.IsType<WorkflowDispatchRecord>(await dispatchStore.FindAsync(run.Dispatch.DispatchId));
        if (scenario == "ended")
            Assert.Equal(WorkflowDispatchStatus.DispatchFailed, dispatch.Status);
        var request = new WorkflowExecutionStartDispatchRequest(
            artifactId: dispatch.ChildExecutable.ArtifactId,
            requestedBy: dispatch.Authority.SystemIdentity,
            workflowExecutionId: scenario == "unknown-child" ? "child-nobody-committed" : dispatch.ChildWorkflowExecutionId,
            idempotencyKey: null,
            metadata: null,
            variables: null,
            inputs: new Dictionary<string, object?>(),
            stimulusInput: null,
            triggerNodeId: null,
            runKind: dispatch.RunKind,
            sourceSelection: null,
            provenanceRequirement: WorkflowExecutableProvenanceRequirement.AllowReferenceLessLegacy,
            parentWorkflowExecutionId: dispatch.ParentWorkflowExecutionId,
            correlationId: scenario == "other-correlation" ? "correlation-other" : dispatch.CorrelationId,
            tenantId: dispatch.TenantId,
            partition: dispatch.Partition,
            authority: dispatch.Authority,
            startAuthority: WorkflowExecutableStartAuthority.CommittedDispatch,
            dispatchNestingDepth: dispatch.DispatchNestingDepth,
            testScope: dispatch.TestScope);

        var exception = await Assert.ThrowsAsync<Elsa.Workflows.Runtime.Core.Exceptions.WorkflowExecutableStartRejectedException>(async () =>
            await scope.ServiceProvider.GetRequiredService<IWorkflowStartDispatcher>().DispatchAsync(
                request, WorkflowExecutableReferenceScope.Published));

        Assert.Equal(reasonCode, exception.ReasonCode);
    }

    [Fact]
    public async Task Start_delivered_again_after_the_child_ran_is_answered_from_the_child_and_starts_nothing()
    {
        // The record has ended because its child completed. A late redelivery is not refused as a new start: it finds
        // the child that exists, as a redelivery of every other dispatch start does.
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var run = await fixture.StartParentAsync(
            caseId: "authority-late-redelivery",
            parentWorkflowExecutionId: "parent-authority-late-redelivery",
            parentCorrelationId: "correlation-parent",
            computedTarget: new(DispatchWorkflowRuntimeTestFixture.ChildIdentity.DefinitionId));
        await fixture.SweepAsync();
        Assert.Equal(WorkflowExecutionStatus.Completed, (await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId))?.Status);

        await using var scope = fixture.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IPersistenceAccessContextBinder>().Bind(
            PersistenceAccessContext.Scoped(new PersistenceScope(run.Dispatch.TenantId!)));
        var dispatch = Assert.IsType<WorkflowDispatchRecord>(
            await scope.ServiceProvider.GetRequiredService<IWorkflowDispatchStore>().FindAsync(run.Dispatch.DispatchId));
        Assert.Equal(WorkflowDispatchStatus.Completed, dispatch.Status);

        var result = await scope.ServiceProvider.GetRequiredService<IWorkflowStartDispatcher>().DispatchAsync(
            new WorkflowExecutionStartDispatchRequest(
                artifactId: dispatch.ChildExecutable.ArtifactId,
                requestedBy: dispatch.Authority.SystemIdentity,
                workflowExecutionId: dispatch.ChildWorkflowExecutionId,
                idempotencyKey: null,
                metadata: null,
                variables: null,
                inputs: new Dictionary<string, object?>(),
                stimulusInput: null,
                triggerNodeId: null,
                runKind: dispatch.RunKind,
                sourceSelection: null,
                provenanceRequirement: WorkflowExecutableProvenanceRequirement.AllowReferenceLessLegacy,
                parentWorkflowExecutionId: dispatch.ParentWorkflowExecutionId,
                correlationId: dispatch.CorrelationId,
                tenantId: dispatch.TenantId,
                partition: dispatch.Partition,
                authority: dispatch.Authority,
                startAuthority: WorkflowExecutableStartAuthority.CommittedDispatch,
                dispatchNestingDepth: dispatch.DispatchNestingDepth,
                testScope: dispatch.TestScope),
            WorkflowExecutableReferenceScope.Published);

        Assert.Equal(WorkflowExecutionCommandDispatchStatus.Duplicate, result.CommandDispatch.Status);
        Assert.Single(fixture.ChildProbe.Observations);
    }
}
