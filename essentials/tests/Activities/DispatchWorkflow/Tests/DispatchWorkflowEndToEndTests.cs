using System.Text.Json;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Activities.DispatchWorkflow.Runtime.Models;
using Elsa.Activities.DispatchWorkflow.Runtime.Services;
using Elsa.Activities.Testing;
using Elsa.Testing;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Checkpoints;
using Elsa.Workflows.Runtime.Services.Incidents;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Activities.DispatchWorkflow.Tests;

public sealed class DispatchWorkflowEndToEndTests
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Child_admission_uses_its_pinned_null_policy_independently_of_parent(bool childDefaultOnNull)
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync(
            childValuePolicies: new(childDefaultOnNull, false));
        var inputs = new Dictionary<string, object?> { ["message"] = "child null contract", ["count"] = null };
        async Task<ParentDispatchRun> Start() => await fixture.StartParentAsync("null-policy", "parent-null-policy", "correlation",
            dispatchInputs: inputs, parentValuePolicies: new(!childDefaultOnNull, false));
        if (!childDefaultOnNull)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(Start);
            Assert.Contains("null", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(await fixture.ListDispatchesAsync("parent-null-policy"));
            Assert.Empty(fixture.ChildProbe.Observations);
            Assert.DoesNotContain(fixture.Actors.Envelopes, envelope => envelope.WorkflowExecutionId != "parent-null-policy" &&
                envelope.Command.Kind == WorkflowExecutionCommandKind.Start);
            return;
        }
        var run = await Start();
        Assert.Equal(1, (await fixture.SweepAsync()).OutboxDeliveredCount);
        Assert.Equal(WorkflowExecutionStatus.Completed, (await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId))!.Status);
        var observed = Assert.Single(fixture.ChildProbe.Observations).WorkflowInputs;
        Assert.Equal(0, observed["count"]);
        Assert.Null(observed["tenant"]);
        Assert.Equal("from-default", observed["defaulted"]);
    }

    [Fact]
    public async Task Detached_test_child_survives_parent_completion_until_scope_teardown()
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var testScope = NewTestScope("scope-detached-parent-complete");
        var run = await fixture.StartParentAsync(
            caseId: "test-detached-parent-complete",
            parentWorkflowExecutionId: "parent-test-detached-parent-complete",
            parentCorrelationId: "correlation-parent",
            runKind: WorkflowRunKind.TestRun,
            testScope: testScope);

        Assert.Equal(WorkflowExecutionStatus.Completed, (await fixture.FindWorkflowAsync(run.Start.WorkflowExecutionId))?.Status);
        Assert.Equal(WorkflowDispatchStatus.Pending, run.Dispatch.Status);

        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<IWorkflowTestScopeCleaner>().CloseAsync(
                testScope.ScopeId,
                WorkflowTestScopeCloseReason.ExplicitTeardown,
                DispatchWorkflowRuntimeTestFixture.Now.AddMinutes(1));
            Assert.Equal(1, result.CancelledBeforeAdmission);
        }

        Assert.Equal(WorkflowDispatchStatus.Cancelled, Assert.Single(await fixture.ListDispatchesAsync(run.Start.WorkflowExecutionId)).Status);
        Assert.Null(await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId));
        Assert.Equal(1, (await fixture.SweepAsync()).OutboxDeliveredCount);
        Assert.Null(await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId));
    }

    [Fact]
    public async Task Waited_test_child_preserves_production_success_and_is_not_direct_scope_cleanup_target()
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var testScope = NewTestScope("scope-waited-parity");
        var run = await fixture.StartParentAsync(
            caseId: "test-waited-parity",
            parentWorkflowExecutionId: "parent-test-waited-parity",
            parentCorrelationId: "correlation-parent",
            waitForCompletion: true,
            runKind: WorkflowRunKind.TestRun,
            testScope: testScope);

        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<IWorkflowTestScopeCleaner>().CloseAsync(
                testScope.ScopeId,
                WorkflowTestScopeCloseReason.ExplicitTeardown,
                DispatchWorkflowRuntimeTestFixture.Now.AddMinutes(1));
            Assert.Equal(0, result.CancelledBeforeAdmission);
            Assert.Equal(0, result.CancellationQueued);
        }

        Assert.Equal(WorkflowDispatchStatus.Pending, Assert.Single(await fixture.ListDispatchesAsync(run.Start.WorkflowExecutionId)).Status);
        Assert.Equal(1, (await fixture.SweepAsync()).OutboxDeliveredCount);
        Assert.Equal(1, (await fixture.SweepAsync()).OutboxDeliveredCount);
        Assert.Equal(WorkflowExecutionStatus.Completed, (await fixture.FindWorkflowAsync(run.Start.WorkflowExecutionId))?.Status);
        Assert.Equal(WorkflowExecutionStatus.Completed, (await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId))?.Status);
        Assert.Equal(WorkflowDispatchStatus.Completed, Assert.Single(await fixture.ListDispatchesAsync(run.Start.WorkflowExecutionId)).Status);
    }

    [Fact]
    public async Task Expiry_sweep_fences_scope_before_stopping_prepared_test_target()
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var scopeStore = fixture.Services.GetRequiredService<IWorkflowTestScopeStore>();
        var targetStore = fixture.Services.GetRequiredService<ITestRunTargetStore>();
        var expiresAt = DispatchWorkflowRuntimeTestFixture.Now.AddMinutes(1);
        var testScope = new WorkflowTestScope(
            "scope-expired-target",
            expiresAt,
            null,
            new WorkflowExecutionPartition(WorkflowExecutionPartition.DefaultValue));
        await scopeStore.CreateAsync(testScope, DispatchWorkflowRuntimeTestFixture.Now);

        var executable = new WorkflowExecutableIdentity("artifact-test-target", "definition-test-target", "draft:expired", "draft", "sha256:expired");
        var binding = new WorkflowTriggerBinding(
            "binding-expired-target", executable.ArtifactId, executable.DefinitionId, executable.ArtifactVersion,
            executable.ArtifactHash, "node-trigger", "test.trigger", "sha256:trigger", null,
            new Dictionary<string, string>(), DispatchWorkflowRuntimeTestFixture.Now);
        await targetStore.SaveAsync(new TestRunTarget(
            testScope.ScopeId,
            "test-driver",
            "test.provider",
            "fire-now",
            executable,
            "reference-expired-target",
            binding,
            testScope,
            "workflow-designer-test-run",
            "execution-expired-target",
            "command-expired-target",
            new Dictionary<string, JsonElement>(),
            new Dictionary<string, object?>(),
            driverState: null,
            createdAt: DispatchWorkflowRuntimeTestFixture.Now));

        var targetCleaner = new ScopeInspectingTargetCleaner(scopeStore, targetStore);
        var cleaner = new WorkflowTestScopeCleaner(
            scopeStore,
            fixture.Services.GetRequiredService<IWorkflowTestScopeCleanupStore>(),
            fixture.Services.GetRequiredService<IWorkflowDispatchQueryStore>(),
            targetCleaner);
        fixture.AdvanceTime(TimeSpan.FromMinutes(2));

        var swept = await cleaner.SweepAsync(DispatchWorkflowRuntimeTestFixture.Now.AddMinutes(2));

        Assert.Equal(1, swept);
        Assert.True(targetCleaner.ObservedClosingScope);
        Assert.Null(await targetStore.FindAsync(testScope.ScopeId));
        Assert.Equal(WorkflowTestScopeState.Closed, (await scopeStore.FindAsync(testScope.ScopeId))?.State);
    }

    [Theory]
    [InlineData(true, null, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, null, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public async Task Dispatch_PersistsEffectiveCancelPolicy(
        bool waitForCompletion,
        bool? authoredPolicy,
        bool expectedPolicy)
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var run = await fixture.StartParentAsync(
            caseId: $"cancel-policy-{waitForCompletion}-{authoredPolicy}",
            parentWorkflowExecutionId: $"parent-cancel-policy-{waitForCompletion}-{authoredPolicy}",
            parentCorrelationId: "correlation-parent",
            waitForCompletion: waitForCompletion,
            cancelChildOnParentCancellation: authoredPolicy);

        Assert.Equal(expectedPolicy, WorkflowDispatchLifecycle.IsCancellationPropagationEnabled(run.Dispatch));
        Assert.Equal(
            expectedPolicy.ToString().ToLowerInvariant(),
            run.Dispatch.Metadata[WorkflowDispatchLifecycle.CancellationPolicyMetadataKey]);
    }

    [Theory]
    [InlineData(WorkflowExecutionStatus.Faulted, WorkflowDispatchStatus.Faulted, DispatchWorkflowOutcomes.Faulted, WorkflowRunKind.TestRun)]
    [InlineData(WorkflowExecutionStatus.Faulted, WorkflowDispatchStatus.Faulted, DispatchWorkflowOutcomes.Faulted, WorkflowRunKind.PublishedRun)]
    [InlineData(WorkflowExecutionStatus.Cancelled, WorkflowDispatchStatus.Cancelled, DispatchWorkflowOutcomes.Cancelled, WorkflowRunKind.TestRun)]
    [InlineData(WorkflowExecutionStatus.Cancelled, WorkflowDispatchStatus.Cancelled, DispatchWorkflowOutcomes.Cancelled, WorkflowRunKind.PublishedRun)]
    public async Task NonSuccessChild_CompletesParentActivityWithOrdinarySafeOutcome(
        WorkflowExecutionStatus childStatus,
        WorkflowDispatchStatus dispatchStatus,
        string expectedOutcome,
        WorkflowRunKind runKind)
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var caseSuffix = $"{expectedOutcome.ToLowerInvariant()}-{runKind.ToString().ToLowerInvariant()}";
        var run = await fixture.StartParentAsync(
            caseId: $"terminal-{caseSuffix}",
            parentWorkflowExecutionId: $"parent-terminal-{caseSuffix}",
            parentCorrelationId: "correlation-parent",
            waitForCompletion: true,
            runKind: runKind,
            testScope: runKind == WorkflowRunKind.TestRun ? NewTestScope($"scope-terminal-{caseSuffix}") : null);
        if (childStatus == WorkflowExecutionStatus.Faulted)
        {
            await fixture.Services.GetRequiredService<IIncidentStateStore>().TryAddAsync(new IncidentState(
                "incident-child",
                run.Identity.ChildWorkflowExecutionId,
                "activity-child",
                "node-child",
                IncidentSeverity.Error,
                IncidentStatus.Blocking,
                null,
                "SecretException",
                "secret child message",
                DispatchWorkflowRuntimeTestFixture.Now,
                null,
                new Dictionary<string, string> { ["unsafe"] = "secret diagnostic payload" }));
        }

        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<RuntimeCheckpointCommitter>()
                .CommitAsync(NewTerminalCommit(run, childStatus));
            Assert.True(result.Succeeded);
        }

        var resumeIntent = Assert.Single(
            CheckpointCommitIntents.IntentsOf(fixture.Checkpoints.SingleIntentCommit(DispatchWorkflowConstants.ResumeParentIntentKind)),
            intent => intent.Kind == DispatchWorkflowConstants.ResumeParentIntentKind);
        await using (var scope = fixture.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ParentResumeExecutor>().HandleAsync(resumeIntent);

        Assert.Equal(WorkflowExecutionStatus.Completed, (await fixture.FindWorkflowAsync(run.Start.WorkflowExecutionId))?.Status);
        var activity = Assert.Single(await fixture.ListActivitiesAsync(run.Start.WorkflowExecutionId));
        Assert.Equal(ActivityExecutionStatus.Completed, activity.Status);
        var outcomes = JsonSerializer.Deserialize<string[]>(activity.Metadata[RuntimeMetadataKeys.CompletionOutcomeNames]);
        Assert.Equal(new[] { expectedOutcome }, outcomes);
        Assert.Empty(await fixture.Services.GetRequiredService<IIncidentStateStore>().ListAsync(run.Start.WorkflowExecutionId));

        var activityResult = ReadActivityResult(activity);
        var dispatchResult = activityResult.Terminal;
        Assert.NotNull(dispatchResult);
        Assert.Equal(dispatchStatus, dispatchResult.Status);
        Assert.Equal(expectedOutcome, activityResult.Status);
        // Spec 1245 FR-002: no child data crosses after a faulted or cancelled child.
        Assert.Equal("{}", activityResult.Output?.GetRawText());
        Assert.Equal(
            childStatus == WorkflowExecutionStatus.Faulted
                ? DispatchWorkflowDiagnostics.FaultedCode
                : DispatchWorkflowDiagnostics.CancelledCode,
            dispatchResult.DiagnosticMetadata[DispatchWorkflowDiagnostics.CodeKey]);
        Assert.DoesNotContain(
            "secret",
            activity.Completion!.Result.InlineValue!.Value.GetRawText(),
            StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(WorkflowRunKind.TestRun)]
    [InlineData(WorkflowRunKind.PublishedRun)]
    public async Task Wait_mode_starts_child_then_resumes_parent_once_with_completed_result(WorkflowRunKind runKind)
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var caseSuffix = runKind.ToString().ToLowerInvariant();
        var run = await fixture.StartParentAsync(
            caseId: $"wait-success-{caseSuffix}",
            parentWorkflowExecutionId: $"parent-wait-success-{caseSuffix}",
            parentCorrelationId: "correlation-parent",
            waitForCompletion: true,
            runKind: runKind,
            testScope: runKind == WorkflowRunKind.TestRun ? NewTestScope($"scope-wait-success-{caseSuffix}") : null);

        Assert.Equal(ActivityExecutionStatus.Suspended, run.Activity.Status);
        Assert.Equal(runKind, run.Dispatch.RunKind);
        Assert.NotNull(await fixture.FindBookmarkAsync(run.Start.WorkflowExecutionId, run.Identity.WaitBookmarkId));
        Assert.Null(await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId));

        var childSweep = await fixture.SweepAsync();
        Assert.Equal(1, childSweep.OutboxDeliveredCount);
        var child = await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId);
        Assert.Equal(WorkflowExecutionStatus.Completed, child?.Status);
        Assert.Equal(runKind, child?.RunKind);
        Assert.Equal(WorkflowDispatchStatus.Completed, Assert.Single(await fixture.ListDispatchesAsync(run.Start.WorkflowExecutionId)).Status);

        var resumeSweep = await fixture.SweepAsync();
        Assert.Equal(1, resumeSweep.OutboxDeliveredCount);
        Assert.Null(await fixture.FindBookmarkAsync(run.Start.WorkflowExecutionId, run.Identity.WaitBookmarkId));
        var parent = await fixture.FindWorkflowAsync(run.Start.WorkflowExecutionId);
        var parentIncidents = await fixture.Services.GetRequiredService<IIncidentStateStore>().ListAsync(run.Start.WorkflowExecutionId);
        Assert.True(
            parent?.Status == WorkflowExecutionStatus.Completed,
            $"Parent ended as {parent?.Status}/{parent?.SubStatus}. " +
            string.Join(" | ", parentIncidents.Select(incident => $"{incident.FailureType}: {incident.Message}")));
        var activity = Assert.Single(await fixture.ListActivitiesAsync(run.Start.WorkflowExecutionId));
        Assert.Equal(ActivityExecutionStatus.Completed, activity.Status);

        var activityResult = ReadActivityResult(activity);
        var result = activityResult.Terminal;
        Assert.NotNull(result);
        Assert.Equal(run.Identity.ChildWorkflowExecutionId, result.ChildWorkflowExecutionId);
        Assert.Equal(WorkflowDispatchStatus.Completed, result.Status);
        Assert.Equal(DispatchWorkflowOutcomes.Completed, activityResult.Status);
        Assert.Equal("{}", activityResult.Output?.GetRawText());

        var duplicateSweep = await fixture.SweepAsync();
        Assert.Equal(0, duplicateSweep.OutboxAttemptedCount);
        Assert.Single(fixture.Actors.Envelopes, envelope =>
            envelope.WorkflowExecutionId == run.Start.WorkflowExecutionId &&
            envelope.Command.Kind == WorkflowExecutionCommandKind.ResumeBookmark);
    }

    [Fact]
    public async Task In_memory_wait_converges_in_process_but_process_recreation_has_no_durable_state()
    {
        const string parentWorkflowExecutionId = "parent-process-local";
        string bookmarkId;

        await using (var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync())
        {
            var run = await fixture.StartParentAsync(
                caseId: "process-local",
                parentWorkflowExecutionId: parentWorkflowExecutionId,
                parentCorrelationId: "correlation-parent",
                waitForCompletion: true);
            bookmarkId = run.Identity.WaitBookmarkId;

            await fixture.SweepAsync();
            await fixture.SweepAsync();

            Assert.Equal(
                WorkflowExecutionStatus.Completed,
                (await fixture.FindWorkflowAsync(parentWorkflowExecutionId))?.Status);
            Assert.Null(await fixture.FindBookmarkAsync(parentWorkflowExecutionId, bookmarkId));
        }

        await using var recreated = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        Assert.Null(await recreated.FindWorkflowAsync(parentWorkflowExecutionId));
        Assert.Null(await recreated.FindBookmarkAsync(parentWorkflowExecutionId, bookmarkId));
        Assert.Empty(await recreated.ListDispatchesAsync(parentWorkflowExecutionId));
    }

    private static RuntimeCheckpointCommit NewTerminalCommit(
        ParentDispatchRun run,
        WorkflowExecutionStatus status)
    {
        var terminalAt = DispatchWorkflowRuntimeTestFixture.Now.AddMinutes(1);
        var child = new WorkflowExecutionState(
            run.Identity.ChildWorkflowExecutionId,
            run.Dispatch.ChildExecutable,
            status,
            null,
            DispatchWorkflowRuntimeTestFixture.Now,
            DispatchWorkflowRuntimeTestFixture.Now,
            terminalAt,
            terminalAt,
            run.Dispatch.CorrelationId,
            run.Start.WorkflowExecutionId,
            run.Dispatch.TenantId,
            new Dictionary<string, string>())
        {
            RunKind = run.Dispatch.RunKind,
            PinnedSource = run.Dispatch.ChildSource,
            Partition = run.Dispatch.Partition,
            Authority = run.Dispatch.Authority,
            DispatchNestingDepth = 1
        };
        var checkpointName = status == WorkflowExecutionStatus.Faulted
            ? RuntimeCheckpointNames.WorkflowFaulted
            : RuntimeCheckpointNames.WorkflowCancelled;
        return new RuntimeCheckpointCommit(
            $"commit:{child.WorkflowExecutionId}:{checkpointName}",
            new RuntimeCheckpoint(
                $"checkpoint:{child.WorkflowExecutionId}:{checkpointName}",
                checkpointName,
                child.WorkflowExecutionId,
                terminalAt,
                [],
                new Dictionary<string, string>()),
            new RuntimeCheckpointStateChangeSet(
                new RuntimeStateChange<WorkflowExecutionState>(
                    child.WorkflowExecutionId,
                    RuntimeStateChangeOperation.Upsert,
                    child,
                    new Dictionary<string, string>()),
                null,
                [], [], [], [], []),
            [],
            new Dictionary<string, string>());
    }

    [Fact]
    public async Task Threefold_wait_start_terminal_and_resume_replays_converge_once()
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var run = await fixture.StartParentAsync(
            caseId: "triple-replay",
            parentWorkflowExecutionId: "parent-triple-replay",
            parentCorrelationId: "correlation-parent",
            waitForCompletion: true);

        for (var attempt = 0; attempt < 3; attempt++)
            await fixture.ReplayAsync(run.CompletionCommit);

        var startIntent = Assert.Single(
            run.CompletionCommit.PostCommitIntents,
            intent => intent.Kind == DispatchWorkflowConstants.StartChildIntentKind);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var childStart = scope.ServiceProvider.GetRequiredService<ChildStartExecutor>();
            for (var attempt = 0; attempt < 3; attempt++)
                await childStart.HandleAsync(startIntent);
        }

        var terminalCommit = fixture.Checkpoints.SingleIntentCommit(DispatchWorkflowConstants.ResumeParentIntentKind);
        for (var attempt = 0; attempt < 3; attempt++)
            await fixture.ReplayAsync(terminalCommit);

        var resumeIntent = Assert.Single(
            CheckpointCommitIntents.IntentsOf(terminalCommit),
            intent => intent.Kind == DispatchWorkflowConstants.ResumeParentIntentKind);
        await using (var scope = fixture.Services.CreateAsyncScope())
        {
            var parentResume = scope.ServiceProvider.GetRequiredService<ParentResumeExecutor>();
            for (var attempt = 0; attempt < 3; attempt++)
                await parentResume.HandleAsync(resumeIntent);
        }

        var acknowledgementSweep = await fixture.SweepAsync();
        Assert.True(acknowledgementSweep.OutboxDeliveredCount >= 2);
        for (var attempt = 0; attempt < 3; attempt++)
            Assert.Equal(0, (await fixture.SweepAsync()).OutboxAttemptedCount);

        Assert.Single(fixture.ChildProbe.Observations);
        Assert.Null(await fixture.FindBookmarkAsync(run.Start.WorkflowExecutionId, run.Identity.WaitBookmarkId));
        Assert.Equal(
            WorkflowExecutionStatus.Completed,
            (await fixture.FindWorkflowAsync(run.Start.WorkflowExecutionId))?.Status);
        var activity = Assert.Single(await fixture.ListActivitiesAsync(run.Start.WorkflowExecutionId));
        Assert.Equal(ActivityExecutionStatus.Completed, activity.Status);
        Assert.Equal(
            WorkflowDispatchStatus.Completed,
            Assert.Single(await fixture.ListDispatchesAsync(run.Start.WorkflowExecutionId)).Status);
    }

    [Theory]
    [InlineData(null, "correlation-parent")]
    [InlineData("correlation-override", "correlation-override")]
    public async Task Global_sweep_executes_the_exact_pinned_child_with_inputs_and_parent_lineage(
        string? correlationOverride,
        string expectedCorrelation)
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        await AddDistractorChildSourceAsync(fixture.Services);

        var run = await fixture.StartParentAsync(
            caseId: correlationOverride is null ? "inherit" : "override",
            parentWorkflowExecutionId: correlationOverride is null ? "parent-inherit" : "parent-override",
            parentCorrelationId: "correlation-parent",
            correlationOverride: correlationOverride);

        var parent = await fixture.FindWorkflowAsync(run.Start.WorkflowExecutionId);
        Assert.NotNull(parent);
        Assert.Equal(WorkflowExecutionStatus.Completed, parent.Status);
        Assert.Equal(ActivityExecutionStatus.Completed, run.Activity.Status);
        Assert.Equal(WorkflowDispatchStatus.Pending, run.Dispatch.Status);
        Assert.Equal(run.Identity.ChildWorkflowExecutionId, run.Dispatch.ChildWorkflowExecutionId);
        Assert.Equal(DispatchWorkflowRuntimeTestFixture.ChildIdentity, run.Dispatch.ChildExecutable);
        Assert.Equal("source-child", run.Dispatch.ChildSource.SourceReferenceId);
        Assert.Equal(expectedCorrelation, run.Dispatch.CorrelationId);
        Assert.Equal("tenant-42", run.Dispatch.TenantId);
        Assert.Equal(new WorkflowExecutionPartition("partition-eu"), run.Dispatch.Partition);
        Assert.Equal(WorkflowRunKind.BackgroundWeaverRun, run.Dispatch.RunKind);
        Assert.Equal(1, run.Dispatch.DispatchNestingDepth);
        Assert.Equal(run.Start.WorkflowExecutionId, run.Dispatch.Authority.SystemIdentity);
        Assert.Equal("root-initiator", run.Dispatch.Authority.RootInitiator);
        Assert.Equal("root-request", run.Dispatch.Authority.Metadata["authority.source"]);
        Assert.Contains(
            run.CompletionCommit.PostCommitIntents,
            intent => intent.Kind == DispatchWorkflowConstants.StartChildIntentKind &&
                      intent.IntentId == run.Identity.StartIntentId);

        Assert.Equal(
            run.Identity.ChildWorkflowExecutionId,
            ReadActivityResult(run.Activity).ChildWorkflowExecutionId);

        // The parent is durably complete before global delivery has activated or materialized the child.
        Assert.Null(await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId));
        Assert.Empty(fixture.ChildProbe.Observations);
        Assert.DoesNotContain(
            fixture.Actors.Activations,
            activation => activation.WorkflowExecutionId == run.Identity.ChildWorkflowExecutionId);
        Assert.DoesNotContain(
            fixture.Actors.Envelopes,
            envelope => envelope.WorkflowExecutionId == run.Identity.ChildWorkflowExecutionId);

        var sweep = await fixture.SweepAsync();

        Assert.Equal(1, sweep.OutboxAttemptedCount);
        Assert.Equal(1, sweep.OutboxDeliveredCount);
        Assert.Equal(0, sweep.OutboxFailedCount);
        var child = await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId);
        Assert.NotNull(child);
        Assert.Equal(WorkflowExecutionStatus.Completed, child.Status);
        Assert.Equal(1, child.DispatchNestingDepth);

        var childActivation = Assert.Single(
            fixture.Actors.Activations,
            activation => activation.WorkflowExecutionId == run.Identity.ChildWorkflowExecutionId &&
                          activation.Reason == WorkflowExecutionActorActivationReason.Start);
        Assert.Equal(run.Start.WorkflowExecutionId, childActivation.RequestedBy);
        Assert.Equal(new WorkflowExecutionPartition("partition-eu"), childActivation.Partition);

        var childEnvelope = Assert.Single(
            fixture.Actors.Envelopes,
            envelope => envelope.WorkflowExecutionId == run.Identity.ChildWorkflowExecutionId &&
                        envelope.Command.Kind == WorkflowExecutionCommandKind.Start);
        Assert.Equal(run.Identity.StartIdempotencyKey, childEnvelope.IdempotencyKey);
        Assert.Equal(new WorkflowExecutionPartition("partition-eu"), childEnvelope.Partition);
        var start = childEnvelope.Command.Payload!.Value.Deserialize<WorkflowExecutionStartCommandPayload>(Elsa.Serialization.Core.JsonBaseline.Options)!;
        Assert.Equal(DispatchWorkflowRuntimeTestFixture.ChildIdentity, start.PinnedExecutable);
        Assert.Null(start.PinnedSource);
        Assert.Equal(WorkflowExecutableStartAuthorityKind.RetainedDependency, start.StartAuthority!.Kind);
        Assert.Equal(run.Start.PinnedExecutable.ArtifactId, start.StartAuthority.RetainedDependency!.ParentArtifactId);
        Assert.Equal(run.Start.PinnedExecutable.ArtifactHash, start.StartAuthority.RetainedDependency.ParentArtifactHash);
        Assert.Equal("node-dispatch", start.StartAuthority.RetainedDependency.DispatchNodeId);
        Assert.Equal(run.Start.WorkflowExecutionId, start.ParentWorkflowExecutionId);
        Assert.Equal(expectedCorrelation, start.CorrelationId);
        Assert.Equal("tenant-42", start.TenantId);
        Assert.Equal(new WorkflowExecutionPartition("partition-eu"), start.Partition);
        Assert.Equal(WorkflowRunKind.BackgroundWeaverRun, start.RunKind);
        Assert.Equal(1, start.DispatchNestingDepth);
        Assert.Equal(run.Start.WorkflowExecutionId, start.Authority!.SystemIdentity);
        Assert.Equal("root-initiator", start.Authority.RootInitiator);
        Assert.Equal("root-request", start.Authority.Metadata["authority.source"]);
        Assert.Empty(start.Variables);
        Assert.Equal(4, start.Inputs.Count);
        Assert.Equal("hello child", start.Inputs["message"].GetString());
        Assert.Equal(7, start.Inputs["count"].GetInt32());
        Assert.Equal("workflow-input-tenant", start.Inputs["tenant"].GetString());
        Assert.Equal("from-default", start.Inputs["defaulted"].GetString());
        Assert.Null(start.StimulusInput);
        Assert.Null(start.TriggerNodeId);

        var observation = Assert.Single(fixture.ChildProbe.Observations);
        Assert.Equal(run.Identity.ChildWorkflowExecutionId, observation.WorkflowExecutionId);
        Assert.Equal("hello child", Assert.IsType<string>(observation.WorkflowInputs["message"]));
        Assert.Equal(7, Assert.IsType<int>(observation.WorkflowInputs["count"]));
        Assert.Equal("workflow-input-tenant", Assert.IsType<string>(observation.WorkflowInputs["tenant"]));
        Assert.Equal("from-default", Assert.IsType<string>(observation.WorkflowInputs["defaulted"]));
        Assert.Equal(4, observation.WorkflowInputs.Count);
    }

    [Fact]
    public async Task Equivalent_activity_replay_and_repeated_sweeps_converge_on_one_logical_child()
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var run = await fixture.StartParentAsync(
            caseId: "replay",
            parentWorkflowExecutionId: "parent-replay",
            parentCorrelationId: "correlation-parent");

        await fixture.ReplayAsync(run.CompletionCommit);
        Assert.Single(await fixture.ListDispatchesAsync(run.Start.WorkflowExecutionId));
        Assert.Empty(fixture.ChildProbe.Observations);

        var firstSweep = await fixture.SweepAsync();
        var secondSweep = await fixture.SweepAsync();
        await fixture.ReplayAsync(run.CompletionCommit);
        var postReplaySweep = await fixture.SweepAsync();

        Assert.Equal(1, firstSweep.OutboxDeliveredCount);
        Assert.Equal(0, secondSweep.OutboxAttemptedCount);
        Assert.Equal(0, postReplaySweep.OutboxAttemptedCount);
        Assert.Single(await fixture.ListDispatchesAsync(run.Start.WorkflowExecutionId));
        Assert.Single(fixture.ChildProbe.Observations);
        Assert.Single(
            fixture.Actors.Envelopes,
            envelope => envelope.WorkflowExecutionId == run.Identity.ChildWorkflowExecutionId &&
                        envelope.Command.Kind == WorkflowExecutionCommandKind.Start);
        var child = await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId);
        Assert.NotNull(child);
        Assert.Equal(1, child.DispatchNestingDepth);
    }

    [Fact]
    public async Task Default_limit_accepts_depths_1_through_32_and_rejects_attempted_33()
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();

        for (var childDepth = 1; childDepth <= 32; childDepth++)
        {
            var run = await fixture.StartParentAsync(
                caseId: $"depth-{childDepth}",
                parentWorkflowExecutionId: $"parent-depth-{childDepth}",
                parentCorrelationId: "correlation-depth",
                dispatchNestingDepth: childDepth - 1);

            Assert.Equal(childDepth, run.Dispatch.DispatchNestingDepth);
            var sweep = await fixture.SweepAsync();
            Assert.Equal(1, sweep.OutboxDeliveredCount);
            Assert.Equal(
                childDepth,
                (await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId))!.DispatchNestingDepth);
        }

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await fixture.StartParentAsync(
                "depth-33",
                "parent-depth-33",
                "correlation-depth",
                dispatchNestingDepth: 32));

        Assert.Contains("nesting depth 33", exception.Message, StringComparison.Ordinal);
        Assert.Empty(await fixture.ListDispatchesAsync("parent-depth-33"));
    }

    [Fact]
    public async Task Custom_limit_uses_the_same_inclusive_boundary()
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync(maxNestingDepth: 2);
        var run = await fixture.StartParentAsync(
            "custom-depth-2",
            "parent-custom-depth-2",
            "correlation-depth",
            dispatchNestingDepth: 1);

        Assert.Equal(2, run.Dispatch.DispatchNestingDepth);
        await fixture.SweepAsync();
        Assert.Equal(2, (await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId))!.DispatchNestingDepth);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await fixture.StartParentAsync(
                "custom-depth-3",
                "parent-custom-depth-3",
                "correlation-depth",
                dispatchNestingDepth: 2));
        Assert.Contains("maximum of 2", exception.Message, StringComparison.Ordinal);
        Assert.Empty(await fixture.ListDispatchesAsync("parent-custom-depth-3"));
    }

    [Fact]
    public async Task Three_transient_start_failures_then_success_preserve_every_logical_identity()
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var run = await fixture.StartParentAsync(
            caseId: "transient-recovery",
            parentWorkflowExecutionId: "parent-transient-recovery",
            parentCorrelationId: "correlation-parent");
        await using var scope = fixture.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IPersistenceAccessContextBinder>().Bind(
            PersistenceAccessContext.Scoped(new PersistenceScope(run.Dispatch.TenantId!)));
        var timeProvider = fixture.Services.GetRequiredService<TimeProvider>();
        var outboxStore = scope.ServiceProvider.GetRequiredService<IRuntimePostCommitOutboxStore>();
        var dispatchStore = scope.ServiceProvider.GetRequiredService<IWorkflowDispatchStore>();
        var flakyStartDispatcher = new FlakyStartDispatcher(
            scope.ServiceProvider.GetRequiredService<IWorkflowStartDispatcher>(),
            transientFailureCount: 3);
        var processor = new RuntimePostCommitOutboxProcessor(
            outboxStore,
            new HandlerIntentDispatcher(new ChildStartExecutor(flakyStartDispatcher, dispatchStore, timeProvider)),
            timeProvider,
            DefaultRuntimeFaultCapturePolicy.CreateDefault(),
            dispatchStore);
        var observedOutboxIds = new List<string>();
        var observedIntentIds = new List<string>();

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            var pending = Assert.Single(await outboxStore.GetDeliverableAsync(new RuntimePostCommitOutboxQuery(
                timeProvider.GetUtcNow(),
                limit: 10,
                intentKind: DispatchWorkflowConstants.StartChildIntentKind)));
            observedOutboxIds.Add(pending.OutboxItemId);
            observedIntentIds.Add(pending.Intent.IntentId);

            var result = await processor.ProcessAsync(new RuntimePostCommitOutboxProcessRequest(
                limit: 10,
                intentKind: DispatchWorkflowConstants.StartChildIntentKind));
            Assert.Equal(
                attempt < 4 ? RuntimePostCommitOutboxStatus.FailedRetryable : RuntimePostCommitOutboxStatus.Delivered,
                Assert.Single(result.Items).RequestedDeliveryResultStatus);
            if (attempt < 4)
                fixture.AdvanceTime(TimeSpan.FromSeconds(1));
        }

        Assert.All(observedOutboxIds, id => Assert.Equal(observedOutboxIds[0], id));
        Assert.All(observedIntentIds, id => Assert.Equal(run.Identity.StartIntentId, id));
        Assert.Equal(4, flakyStartDispatcher.Requests.Count);
        Assert.All(flakyStartDispatcher.Requests, request =>
        {
            Assert.Equal(run.Identity.ChildWorkflowExecutionId, request.WorkflowExecutionId);
            Assert.Equal(run.Identity.StartIdempotencyKey, request.IdempotencyKey);
            Assert.Equal(run.Dispatch.ChildExecutable.ArtifactId, request.ArtifactId);
            Assert.Equal(run.Dispatch.ParentWorkflowExecutionId, request.ParentWorkflowExecutionId);
        });
        Assert.Single(fixture.ChildProbe.Observations);
        Assert.Single(
            fixture.Actors.Envelopes,
            envelope => envelope.WorkflowExecutionId == run.Identity.ChildWorkflowExecutionId &&
                        envelope.Command.Kind == WorkflowExecutionCommandKind.Start);
    }

    [Fact]
    public async Task Detached_exhaustion_redrive_and_success_reuse_the_original_child_without_reopening_parent()
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var run = await fixture.StartParentAsync(
            caseId: "detached-redrive",
            parentWorkflowExecutionId: "parent-detached-redrive",
            parentCorrelationId: "correlation-parent");
        var parentBefore = Assert.IsType<WorkflowExecutionState>(await fixture.FindWorkflowAsync(run.Start.WorkflowExecutionId));
        var parentEnvelopeCount = fixture.Actors.Envelopes.Count(item =>
            item.WorkflowExecutionId == run.Start.WorkflowExecutionId);

        await using var scope = fixture.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IPersistenceAccessContextBinder>().Bind(
            PersistenceAccessContext.Scoped(new PersistenceScope(run.Dispatch.TenantId!)));
        var timeProvider = fixture.Services.GetRequiredService<TimeProvider>();
        var outboxStore = scope.ServiceProvider.GetRequiredService<IRuntimePostCommitOutboxStore>();
        var dispatchStore = scope.ServiceProvider.GetRequiredService<IWorkflowDispatchStore>();
        var original = Assert.Single(await outboxStore.GetDeliverableAsync(new RuntimePostCommitOutboxQuery(
            timeProvider.GetUtcNow(),
            10,
            intentKind: DispatchWorkflowConstants.StartChildIntentKind)));
        var unavailable = new FlakyStartDispatcher(
            scope.ServiceProvider.GetRequiredService<IWorkflowStartDispatcher>(),
            transientFailureCount: int.MaxValue);
        var failingProcessor = new RuntimePostCommitOutboxProcessor(
            outboxStore,
            new HandlerIntentDispatcher(new ChildStartExecutor(unavailable, dispatchStore, timeProvider)),
            timeProvider,
            DefaultRuntimeFaultCapturePolicy.CreateDefault(),
            dispatchStore,
            [new WorkflowDispatchDeliveryFailureProjector(dispatchStore)],
            logger: null);

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            var result = await failingProcessor.ProcessAsync(new RuntimePostCommitOutboxProcessRequest(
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
        Assert.True(WorkflowDispatchLifecycle.IsRedriveEligible(failed));
        var deadLetter = Assert.IsType<RuntimePostCommitOutboxItem>(await ((IPostCommitOutboxLookupStore)outboxStore)
            .FindAsync(original.OutboxItemId));
        Assert.Equal(RuntimePostCommitOutboxStatus.FailedFinal, deadLetter.Status);

        var redrive = await scope.ServiceProvider.GetRequiredService<IWorkflowDispatchRedriveStore>().RedriveAsync(
            new WorkflowDispatchRedriveRequest(run.Dispatch.DispatchId, "operator-request-1", timeProvider.GetUtcNow()));
        Assert.Equal(WorkflowDispatchRedriveDisposition.Accepted, redrive.Disposition);
        Assert.Equal(1, redrive.Generation);
        var redriven = Assert.IsType<RuntimePostCommitOutboxItem>(await ((IPostCommitOutboxLookupStore)outboxStore)
            .FindAsync(original.OutboxItemId));
        Assert.Equal(RuntimePostCommitOutboxStatus.Pending, redriven.Status);
        Assert.Equal(original.Intent.IntentId, redriven.Intent.IntentId);
        Assert.Equal(original.Intent.IdempotencyKey, redriven.Intent.IdempotencyKey);
        Assert.Equal(original.Intent.Payload, redriven.Intent.Payload);
        Assert.True(original.RetryPolicy.IsEquivalentTo(redriven.RetryPolicy));

        var successfulProcessor = new RuntimePostCommitOutboxProcessor(
            outboxStore,
            new HandlerIntentDispatcher(new ChildStartExecutor(
                scope.ServiceProvider.GetRequiredService<IWorkflowStartDispatcher>(),
                dispatchStore,
                timeProvider)),
            timeProvider);
        var delivered = await successfulProcessor.ProcessAsync(new RuntimePostCommitOutboxProcessRequest(
            10,
            intentKind: DispatchWorkflowConstants.StartChildIntentKind));

        Assert.Equal(RuntimePostCommitOutboxStatus.Delivered, Assert.Single(delivered.Items).RequestedDeliveryResultStatus);
        Assert.NotNull(await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId));
        Assert.Single(
            fixture.Actors.Envelopes,
            envelope => envelope.WorkflowExecutionId == run.Identity.ChildWorkflowExecutionId &&
                        envelope.Command.Kind == WorkflowExecutionCommandKind.Start);
        var parentAfter = Assert.IsType<WorkflowExecutionState>(await fixture.FindWorkflowAsync(run.Start.WorkflowExecutionId));
        Assert.Equal(parentBefore.Status, parentAfter.Status);
        Assert.Equal(parentBefore.UpdatedAt, parentAfter.UpdatedAt);
        Assert.Equal(parentEnvelopeCount, fixture.Actors.Envelopes.Count(item =>
            item.WorkflowExecutionId == run.Start.WorkflowExecutionId));
    }

    [Fact]
    public async Task Redrive_of_a_computed_target_starts_the_version_the_step_chose_after_the_workflow_was_published_again()
    {
        // Spec 1255 FR-007: the step chose a version and its record keeps it. Delivery of the child start fails for
        // good, the workflow is published again, and an operator redrives the dispatch. The redriven record is the
        // same record: the child starts on the version the step chose, not on the newer one.
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var run = await fixture.StartParentAsync(
            caseId: "computed-redrive",
            parentWorkflowExecutionId: "parent-computed-redrive",
            parentCorrelationId: "correlation-parent",
            computedTarget: new(DispatchWorkflowRuntimeTestFixture.ChildIdentity.DefinitionId));
        Assert.Equal(DispatchWorkflowRuntimeTestFixture.ChildIdentity.ArtifactId, run.Dispatch.ChildExecutable.ArtifactId);

        await using var scope = fixture.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IPersistenceAccessContextBinder>().Bind(
            PersistenceAccessContext.Scoped(new PersistenceScope(run.Dispatch.TenantId!)));
        var timeProvider = fixture.Services.GetRequiredService<TimeProvider>();
        var outboxStore = scope.ServiceProvider.GetRequiredService<IRuntimePostCommitOutboxStore>();
        var dispatchStore = scope.ServiceProvider.GetRequiredService<IWorkflowDispatchStore>();
        var failingProcessor = new RuntimePostCommitOutboxProcessor(
            outboxStore,
            new HandlerIntentDispatcher(new ChildStartExecutor(
                new FlakyStartDispatcher(
                    scope.ServiceProvider.GetRequiredService<IWorkflowStartDispatcher>(),
                    transientFailureCount: int.MaxValue),
                dispatchStore,
                timeProvider)),
            timeProvider,
            DefaultRuntimeFaultCapturePolicy.CreateDefault(),
            dispatchStore,
            [new WorkflowDispatchDeliveryFailureProjector(dispatchStore)],
            logger: null);
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            await failingProcessor.ProcessAsync(new RuntimePostCommitOutboxProcessRequest(
                10,
                intentKind: DispatchWorkflowConstants.StartChildIntentKind));
            if (attempt < 4)
                fixture.AdvanceTime(TimeSpan.FromSeconds(1));
        }

        var failed = Assert.IsType<WorkflowDispatchRecord>(await dispatchStore.FindAsync(run.Dispatch.DispatchId));
        Assert.Equal(WorkflowDispatchStatus.DispatchFailed, failed.Status);

        await fixture.ReplaceChildPublicationAsync();
        fixture.AdvanceTime(TimeSpan.FromMinutes(2));
        var redrive = await scope.ServiceProvider.GetRequiredService<IWorkflowDispatchRedriveStore>().RedriveAsync(
            new WorkflowDispatchRedriveRequest(run.Dispatch.DispatchId, "operator-request-1", timeProvider.GetUtcNow()));
        Assert.Equal(WorkflowDispatchRedriveDisposition.Accepted, redrive.Disposition);
        var redriven = Assert.IsType<WorkflowDispatchRecord>(await dispatchStore.FindAsync(run.Dispatch.DispatchId));
        Assert.Equal(WorkflowDispatchStatus.Pending, redriven.Status);
        Assert.Equal(run.Dispatch.ChildExecutable, redriven.ChildExecutable);
        Assert.Equal(run.Dispatch.ChildSource.SourceReferenceId, redriven.ChildSource.SourceReferenceId);
        Assert.Equal("true", redriven.Metadata[RuntimeMetadataKeys.DispatchTargetResolvedAtRunTime]);

        var delivered = await new RuntimePostCommitOutboxProcessor(
            outboxStore,
            new HandlerIntentDispatcher(new ChildStartExecutor(
                scope.ServiceProvider.GetRequiredService<IWorkflowStartDispatcher>(),
                dispatchStore,
                timeProvider)),
            timeProvider).ProcessAsync(new RuntimePostCommitOutboxProcessRequest(
                10,
                intentKind: DispatchWorkflowConstants.StartChildIntentKind));

        Assert.Equal(RuntimePostCommitOutboxStatus.Delivered, Assert.Single(delivered.Items).RequestedDeliveryResultStatus);
        var child = Assert.IsType<WorkflowExecutionState>(await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId));
        Assert.Equal(DispatchWorkflowRuntimeTestFixture.ChildIdentity.ArtifactId, child.PinnedExecutable.ArtifactId);
        Assert.Single(
            fixture.Actors.Envelopes,
            envelope => envelope.WorkflowExecutionId == run.Identity.ChildWorkflowExecutionId &&
                        envelope.Command.Kind == WorkflowExecutionCommandKind.Start);
    }

    [Theory]
    [InlineData(WorkflowRunKind.TestRun, false)]
    [InlineData(WorkflowRunKind.TestRun, true)]
    [InlineData(WorkflowRunKind.PublishedRun, false)]
    [InlineData(WorkflowRunKind.PublishedRun, true)]
    public async Task Wait_exhaustion_resumes_parent_once_as_safe_dispatch_failed_and_is_never_redrivable(
        WorkflowRunKind runKind, bool control)
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var caseSuffix = runKind.ToString().ToLowerInvariant() + (control ? "-control" : "");
        var run = await fixture.StartParentAsync(
            caseId: $"wait-delivery-exhaustion-{caseSuffix}",
            parentWorkflowExecutionId: $"parent-wait-delivery-exhaustion-{caseSuffix}",
            parentCorrelationId: "correlation-parent",
            waitForCompletion: true,
            runKind: runKind,
            testScope: runKind == WorkflowRunKind.TestRun ? NewTestScope($"scope-wait-delivery-exhaustion-{caseSuffix}") : null,
            controlConsumerVersion: control ? 1 : null);
        await using var scope = fixture.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IPersistenceAccessContextBinder>().Bind(
            PersistenceAccessContext.Scoped(new PersistenceScope(run.Dispatch.TenantId!)));
        var timeProvider = fixture.Services.GetRequiredService<TimeProvider>();
        var outboxStore = scope.ServiceProvider.GetRequiredService<IRuntimePostCommitOutboxStore>();
        var dispatchStore = scope.ServiceProvider.GetRequiredService<IWorkflowDispatchStore>();
        var unavailable = new FlakyStartDispatcher(
            scope.ServiceProvider.GetRequiredService<IWorkflowStartDispatcher>(),
            transientFailureCount: int.MaxValue);
        var processor = new RuntimePostCommitOutboxProcessor(
            outboxStore,
            new HandlerIntentDispatcher(new ChildStartExecutor(unavailable, dispatchStore, timeProvider)),
            timeProvider,
            DefaultRuntimeFaultCapturePolicy.CreateDefault(),
            dispatchStore,
            [new WorkflowDispatchDeliveryFailureProjector(dispatchStore)],
            logger: null);

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            await processor.ProcessAsync(new RuntimePostCommitOutboxProcessRequest(
                10,
                intentKind: DispatchWorkflowConstants.StartChildIntentKind));
            if (attempt < 4)
                fixture.AdvanceTime(TimeSpan.FromSeconds(1));
        }

        var failed = Assert.IsType<WorkflowDispatchRecord>(await dispatchStore.FindAsync(run.Dispatch.DispatchId));
        Assert.Equal(WorkflowDispatchStatus.DispatchFailed, failed.Status);
        Assert.Equal(runKind, failed.RunKind);
        Assert.False(WorkflowDispatchLifecycle.IsRedriveEligible(failed));
        var beforeResumeRedrive = await scope.ServiceProvider.GetRequiredService<IWorkflowDispatchRedriveStore>().RedriveAsync(
            new WorkflowDispatchRedriveRequest(run.Dispatch.DispatchId, "wait-redrive-before", timeProvider.GetUtcNow()));
        Assert.Equal(WorkflowDispatchRedriveDisposition.NotEligible, beforeResumeRedrive.Disposition);
        var resumeItem = Assert.Single(await outboxStore.GetDeliverableAsync(new RuntimePostCommitOutboxQuery(
            timeProvider.GetUtcNow(),
            10,
            intentKind: DispatchWorkflowConstants.ResumeParentIntentKind)));

        var sweep = await fixture.SweepAsync();
        Assert.Equal(1, sweep.OutboxDeliveredCount);
        Assert.Equal(WorkflowExecutionStatus.Completed, (await fixture.FindWorkflowAsync(run.Start.WorkflowExecutionId))?.Status);
        Assert.Null(await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId));
        var activity = Assert.Single(await fixture.ListActivitiesAsync(run.Start.WorkflowExecutionId),
            item => item.InvocationId == run.Dispatch.ParentActivityExecutionId);
        Assert.Null(activity.ChildControl);
        Assert.Null(activity.ChildControlInbox);
        Assert.Equal(ActivityExecutionStatus.Completed, activity.Status);
        Assert.Equal(
            new[] { DispatchWorkflowOutcomes.DispatchFailed },
            JsonSerializer.Deserialize<string[]>(activity.Metadata[RuntimeMetadataKeys.CompletionOutcomeNames]));
        var activityResult = ReadActivityResult(activity);
        var result = Assert.IsType<DispatchWorkflowResult>(activityResult.Terminal);
        Assert.Equal(WorkflowDispatchStatus.DispatchFailed, result.Status);
        Assert.Equal(DispatchWorkflowOutcomes.DispatchFailed, activityResult.Status);
        Assert.Equal("{}", activityResult.Output?.GetRawText());
        Assert.Equal(
            WorkflowDispatchLifecycle.ReadDeliveryIncidentId(failed),
            result.DiagnosticMetadata[DispatchWorkflowDiagnostics.DeliveryIncidentIdKey]);
        Assert.DoesNotContain(
            "provider",
            activity.Completion!.Result.InlineValue!.Value.GetRawText(),
            StringComparison.OrdinalIgnoreCase);

        var parentResume = scope.ServiceProvider.GetRequiredService<ParentResumeExecutor>();
        await parentResume.HandleAsync(resumeItem.Intent);
        await parentResume.HandleAsync(resumeItem.Intent);
        Assert.Equal(WorkflowExecutionStatus.Completed, (await fixture.FindWorkflowAsync(run.Start.WorkflowExecutionId))?.Status);
        Assert.Equal(control ? 2 : 1, (await fixture.ListActivitiesAsync(run.Start.WorkflowExecutionId)).Count);
        var afterResumeRedrive = await scope.ServiceProvider.GetRequiredService<IWorkflowDispatchRedriveStore>().RedriveAsync(
            new WorkflowDispatchRedriveRequest(run.Dispatch.DispatchId, "wait-redrive-after", timeProvider.GetUtcNow()));
        Assert.Equal(WorkflowDispatchRedriveDisposition.NotEligible, afterResumeRedrive.Disposition);
    }

    /// <summary>
    /// A child start refused by a checkpoint rule, before any child state exists, is refused again on every attempt. It
    /// fails final on its first attempt instead of spending the retry budget, dead-letters with the delivery incident, and
    /// resumes the waiting parent through <c>DispatchFailed</c>. Every failure event carries the refusal.
    /// </summary>
    [Fact]
    public async Task Wait_start_refused_by_a_checkpoint_rule_fails_final_on_its_first_attempt_and_resumes_parent_as_dispatch_failed()
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var run = await fixture.StartParentAsync(
            caseId: "wait-checkpoint-rule-violation",
            parentWorkflowExecutionId: "parent-wait-checkpoint-rule-violation",
            parentCorrelationId: "correlation-parent",
            waitForCompletion: true);
        await using var scope = fixture.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IPersistenceAccessContextBinder>().Bind(
            PersistenceAccessContext.Scoped(new PersistenceScope(run.Dispatch.TenantId!)));
        var timeProvider = fixture.Services.GetRequiredService<TimeProvider>();
        var outboxStore = scope.ServiceProvider.GetRequiredService<IRuntimePostCommitOutboxStore>();
        var dispatchStore = scope.ServiceProvider.GetRequiredService<IWorkflowDispatchStore>();
        // The shape a refused commit reaches the handler in: aggregated with its drain's observer failures.
        var refusal = new AggregateException(new RuntimeCheckpointCommitValidationException("The checkpoint broke a rule."));
        var refusing = new FlakyStartDispatcher(
            scope.ServiceProvider.GetRequiredService<IWorkflowStartDispatcher>(),
            transientFailureCount: int.MaxValue,
            failure: refusal);
        var logger = new RecordingLogger<RuntimePostCommitOutboxProcessor>();
        var processor = new RuntimePostCommitOutboxProcessor(
            outboxStore,
            new HandlerIntentDispatcher(new ChildStartExecutor(refusing, dispatchStore, timeProvider)),
            timeProvider,
            DefaultRuntimeFaultCapturePolicy.CreateDefault(),
            dispatchStore,
            [new WorkflowDispatchDeliveryFailureProjector(dispatchStore)],
            logger);

        var attempt = Assert.Single((await processor.ProcessAsync(new RuntimePostCommitOutboxProcessRequest(
            10,
            intentKind: DispatchWorkflowConstants.StartChildIntentKind))).Items);

        Assert.Equal(RuntimePostCommitOutboxStatus.FailedFinal, attempt.RequestedDeliveryResultStatus);
        Assert.Single(refusing.Requests);
        var deadLetter = Assert.IsType<RuntimePostCommitOutboxItem>(await ((IPostCommitOutboxLookupStore)outboxStore)
            .FindAsync(attempt.OutboxItemId));
        Assert.Equal(RuntimePostCommitOutboxStatus.FailedFinal, deadLetter.Status);
        Assert.Equal(1, deadLetter.DeliveryAttemptCount);
        Assert.Equal("The child workflow could not be started.", deadLetter.LastFailureMessage);
        var failed = Assert.IsType<WorkflowDispatchRecord>(await dispatchStore.FindAsync(run.Dispatch.DispatchId));
        Assert.Equal(WorkflowDispatchStatus.DispatchFailed, failed.Status);
        Assert.Equal(deadLetter.OutboxItemId, WorkflowDispatchLifecycle.ReadDeliveryDeadLetterId(failed));
        Assert.Equal(run.Identity.DeliveryIncidentId(0), WorkflowDispatchLifecycle.ReadDeliveryIncidentId(failed));
        Assert.Equal(1, WorkflowDispatchLifecycle.ReadDeliveryAttemptCount(failed));
        Assert.Equal([68105, 68106, 68101, 68103], logger.Entries.Select(entry => entry.EventId.Id));
        Assert.Equal(nameof(PostCommitFailureKind.Permanent), logger.Entries.Single(entry => entry.EventId.Id == 68101).Fields["FailureKind"]);
        Assert.All(
            logger.Entries.Where(entry => entry.EventId.Id is 68101 or 68103 or 68105),
            entry => Assert.Same(refusal, Assert.IsType<RuntimePostCommitDeliveryException>(entry.Exception).InnerException));

        Assert.Equal(1, (await fixture.SweepAsync()).OutboxDeliveredCount);
        Assert.Equal(WorkflowExecutionStatus.Completed, (await fixture.FindWorkflowAsync(run.Start.WorkflowExecutionId))?.Status);
        Assert.Null(await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId));
        var activity = Assert.Single(await fixture.ListActivitiesAsync(run.Start.WorkflowExecutionId));
        Assert.Equal(
            new[] { DispatchWorkflowOutcomes.DispatchFailed },
            JsonSerializer.Deserialize<string[]>(activity.Metadata[RuntimeMetadataKeys.CompletionOutcomeNames]));
        var result = Assert.IsType<DispatchWorkflowResult>(ReadActivityResult(activity).Terminal);
        Assert.Equal(
            WorkflowDispatchLifecycle.ReadDeliveryIncidentId(failed),
            result.DiagnosticMetadata[DispatchWorkflowDiagnostics.DeliveryIncidentIdKey]);
    }

    [Fact]
    public async Task Same_definition_different_artifact_version_skew_is_bounded_but_allowed()
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var run = await fixture.StartParentAsync(
            "version-skew",
            "parent-version-skew",
            "correlation-version-skew",
            parentDefinitionId: DispatchWorkflowRuntimeTestFixture.ChildIdentity.DefinitionId);

        Assert.NotEqual(run.Start.PinnedExecutable.ArtifactId, run.Dispatch.ChildExecutable.ArtifactId);
        Assert.Equal(run.Start.PinnedExecutable.DefinitionId, run.Dispatch.ChildExecutable.DefinitionId);
        Assert.Equal(1, run.Dispatch.DispatchNestingDepth);

        await fixture.SweepAsync();
        Assert.Equal(1, (await fixture.FindWorkflowAsync(run.Identity.ChildWorkflowExecutionId))!.DispatchNestingDepth);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retained_parent_executes_original_child_after_unpublication_or_replacement(bool replace)
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var run = await fixture.StartParentAsync(
            replace ? "child-replaced" : "child-unpublished",
            replace ? "parent-child-replaced" : "parent-child-unpublished",
            "correlation-retained-child");

        await fixture.ReplaceOrUnpublishChildAsync(replace);
        var sweep = await fixture.SweepAsync();

        Assert.Equal(1, sweep.OutboxDeliveredCount);
        var childStart = Assert.Single(
            fixture.Actors.Envelopes,
            envelope => envelope.WorkflowExecutionId == run.Identity.ChildWorkflowExecutionId &&
                        envelope.Command.Kind == WorkflowExecutionCommandKind.Start);
        var payload = childStart.Command.Payload!.Value.Deserialize<WorkflowExecutionStartCommandPayload>(Elsa.Serialization.Core.JsonBaseline.Options)!;
        Assert.Equal(DispatchWorkflowRuntimeTestFixture.ChildIdentity, payload.PinnedExecutable);
        Assert.Null(payload.PinnedSource);
        Assert.Equal(WorkflowExecutableStartAuthorityKind.RetainedDependency, payload.StartAuthority!.Kind);
        Assert.Single(fixture.ChildProbe.Observations);
    }

    [Fact]
    public async Task Retired_parent_publication_rejects_a_new_root_start_without_materializing_state()
    {
        await using var fixture = await DispatchWorkflowRuntimeTestFixture.CreateAsync();
        var run = await fixture.StartParentAsync(
            "retired-parent",
            "parent-before-retirement",
            "correlation-retired-parent");
        var parentSource = run.Start.PinnedSource!;
        await fixture.Services.GetRequiredService<IWorkflowExecutableSourceReferenceStore>()
            .RetireAsync(parentSource.SourceReferenceId, DispatchWorkflowRuntimeTestFixture.Now.AddMinutes(1), "parent-retired");

        await using var scope = fixture.Services.CreateAsyncScope();
        var exception = await Assert.ThrowsAsync<WorkflowExecutableReferenceRejectedException>(() =>
            scope.ServiceProvider.GetRequiredService<IWorkflowStartDispatcher>().DispatchAsync(
                new WorkflowExecutionStartDispatchRequest(
                    artifactId: run.Start.PinnedExecutable.ArtifactId,
                    requestedBy: "new-root-caller",
                    workflowExecutionId: "parent-after-retirement",
                    sourceSelection: new WorkflowExecutableSourceSelection(parentSource.SourceReferenceId),
                    provenanceRequirement: WorkflowExecutableProvenanceRequirement.RequireLiveReference),
                WorkflowExecutableReferenceScope.Published).AsTask());

        Assert.Equal(WorkflowExecutableReferenceRejectionReason.NoLiveReference, exception.Reason);
        Assert.Null(await fixture.FindWorkflowAsync("parent-after-retirement"));
        Assert.DoesNotContain(
            fixture.Actors.Activations,
            activation => activation.WorkflowExecutionId == "parent-after-retirement");
    }

    private static WorkflowTestScope NewTestScope(string scopeId) =>
        new(
            scopeId,
            DispatchWorkflowRuntimeTestFixture.Now.AddMinutes(30),
            "tenant-42",
            new WorkflowExecutionPartition("partition-eu"));

    private sealed class ScopeInspectingTargetCleaner(
        IWorkflowTestScopeStore scopes,
        ITestRunTargetStore targets) : ITestRunTargetCleaner
    {
        public bool ObservedClosingScope { get; private set; }

        public async ValueTask StopAsync(string testRunId, CancellationToken cancellationToken = default)
        {
            ObservedClosingScope = (await scopes.FindAsync(testRunId, cancellationToken))?.State == WorkflowTestScopeState.Closing;
            await targets.MarkStoppedAsync(testRunId, cancellationToken);
            await targets.RemoveAsync(testRunId, cancellationToken);
        }
    }

    private static DispatchWorkflowActivityResult ReadActivityResult(ActivityExecutionState activity)
    {
        var inlineResult = activity.Completion?.Result.InlineValue;
        Assert.NotNull(inlineResult);
        return Assert.IsType<DispatchWorkflowActivityResult>(
            inlineResult.Value.Deserialize<DispatchWorkflowActivityResult>(SerializerOptions));
    }

    private static ValueTask AddDistractorChildSourceAsync(IServiceProvider services) =>
        services.GetRequiredService<IWorkflowExecutableSourceReferenceStore>().SaveAsync(
            new WorkflowExecutableSourceReference(
                SourceReferenceId: "source-child-distractor",
                ArtifactId: DispatchWorkflowRuntimeTestFixture.ChildIdentity.ArtifactId,
                SourceKind: "WorkflowDefinitionVersion",
                SourceId: "version-child-distractor",
                SourceVersion: "99.0.0",
                DefinitionId: DispatchWorkflowRuntimeTestFixture.ChildIdentity.DefinitionId,
                DefinitionVersionId: "version-child-distractor",
                ArtifactVersion: "99.0.0",
                CreatedAt: DispatchWorkflowRuntimeTestFixture.Now,
                PublishedAt: DispatchWorkflowRuntimeTestFixture.Now,
                Scope: WorkflowExecutableReferenceScope.Published,
                ActivationId: "publication-child-distractor",
                SlotId: "slot-child-distractor"));

    private sealed class HandlerIntentDispatcher(ChildStartExecutor handler) : IRuntimePostCommitIntentDispatcher
    {
        public ValueTask DispatchAsync(RuntimePostCommitIntent intent, CancellationToken cancellationToken = default) =>
            handler.HandleAsync(intent, cancellationToken);
    }

    private sealed class FlakyStartDispatcher(
        IWorkflowStartDispatcher inner,
        int transientFailureCount,
        Exception? failure = null) : IWorkflowStartDispatcher
    {
        internal List<WorkflowExecutionStartDispatchRequest> Requests { get; } = [];

        public ValueTask<WorkflowExecutionStartDispatchResult> DispatchAsync(
            WorkflowExecutionStartDispatchRequest request,
            WorkflowExecutableReferenceScope requiredScope = WorkflowExecutableReferenceScope.Published,
            WorkflowExecutionCommandDispatchOptions? dispatchOptions = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (Requests.Count <= transientFailureCount)
            {
                return ValueTask.FromException<WorkflowExecutionStartDispatchResult>(
                    failure ?? new InvalidOperationException("transient provider outage"));
            }

            return inner.DispatchAsync(request, requiredScope, dispatchOptions, cancellationToken);
        }
    }
}
