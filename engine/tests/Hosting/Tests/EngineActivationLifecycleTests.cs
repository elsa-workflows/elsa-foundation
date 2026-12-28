using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Options;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Triggers;
using Elsa.Workflows.Runtime.Tests.Fixtures;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// What one activation or deactivation leaves behind at each point where it can fail, lose a race or be cancelled: the
/// slot, the source reference, the serving projection, and what the trigger observers were told.
/// </summary>
public sealed class EngineActivationLifecycleTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly WorkflowActivationSource Importer = WorkflowActivationSource.ArtifactReconciliation("prod-drop");

    private readonly Harness _harness = new();

    [Fact]
    public async Task An_undeclared_channel_is_refused_before_mutation_and_leaves_its_running_activation_untouched()
    {
        var incumbent = await _harness.ActivateAsync("incumbent", "artifact-1", slotName: "Preview");
        _harness.ResetCalls();
        _harness.ConfigureChannelPolicy(new()
        {
            AllowAdHocChannels = false,
            Channels = [new() { Name = "preview", DisplayName = "Preview" }]
        });

        var rejected = await _harness.ActivateAsync(
            "candidate",
            "artifact-2",
            incumbent.Slot.Revision,
            slotName: "Preview");

        Assert.False(rejected.Succeeded);
        Assert.Equal(WorkflowActivationOutcome.ChannelNotAllowed, rejected.Outcome);
        Assert.Equal(WorkflowActivationStep.ChannelValidation, rejected.FailedStep);
        Assert.Equal(incumbent.Slot, rejected.Slot);
        Assert.Empty(_harness.Calls);
        Assert.Equal("incumbent", await _harness.SlotActivationAsync("Preview"));
        Assert.Equal(WorkflowActivationProjectionState.Active, await _harness.Bindings.FindActivationStateAsync("incumbent"));
        await _harness.AssertLiveAsync("incumbent");
        Assert.Null(await _harness.References.FindAsync(WorkflowActivationReferenceIdentity.Create("candidate")));
    }

    [Fact]
    public async Task A_declared_channel_is_accepted_when_ad_hoc_channels_are_disabled()
    {
        var harness = new Harness(new()
        {
            AllowAdHocChannels = false,
            Channels = [new() { Name = "production", DisplayName = "Production" }]
        });

        var result = await harness.ActivateAsync("activation-1", "artifact-1", slotName: "production");

        Assert.True(result.Succeeded);
        Assert.Equal(WorkflowActivationOutcome.Activated, result.Outcome);
        Assert.Equal("activation-1", result.Slot.ActiveActivationId);
    }

    [Fact]
    public async Task Default_channel_policy_allows_an_ad_hoc_channel()
    {
        Assert.True(new ActivationChannelOptions().AllowAdHocChannels);
        var harness = new Harness();

        var result = await harness.ActivateAsync("activation-1", "artifact-1", slotName: "canary");

        Assert.True(result.Succeeded);
        Assert.Equal(WorkflowActivationOutcome.Activated, result.Outcome);
    }

    [Fact]
    public async Task Activation_runs_the_atomic_logical_sequence_and_stamps_the_reference()
    {
        var result = await _harness.ActivateAsync("activation-1", "artifact-1");

        Assert.True(result.Succeeded);
        Assert.Equal(WorkflowActivationOutcome.Activated, result.Outcome);
        Assert.Equal("activation-1", result.Slot.ActiveActivationId);
        Assert.Equal(WorkflowActivationReferenceIdentity.Create("activation-1"), result.Reference!.SourceReferenceId);
        Assert.Equal(WorkflowActivationSlotIdentity.Create("definition-1", "default"), result.Reference.SlotId);
        Assert.Equal(["lease", "reference:save", "projection:prepare", "switch:activate", "observer"], _harness.Calls);
        Assert.Equal(["activation-1"], await _harness.ServingAsync());
        Assert.Equal("definition-1", _harness.Observer.LastSnapshot?.DefinitionId);
    }

    [Fact]
    public async Task Replacement_retires_the_predecessor_in_the_switch()
    {
        var first = await _harness.ActivateAsync("activation-1", "artifact-1");
        _harness.ResetCalls();

        var second = await _harness.ActivateAsync("activation-2", "artifact-2", expectedRevision: first.Slot.Revision);

        Assert.Equal(WorkflowActivationOutcome.Activated, second.Outcome);
        Assert.Equal("activation-1", second.ReplacedActivationId);
        Assert.Equal(["lease", "reference:save", "projection:prepare", "switch:activate", "reference:retire", "observer"], _harness.Calls);
        await _harness.AssertRetiredAsync("activation-1", WorkflowActivationSwitchRules.ReplacedRetireReason);
        Assert.Equal(["activation-2"], await _harness.ServingAsync());
    }

    [Fact]
    public async Task Same_artifact_is_idempotent_without_writes_but_takeover_transfers_ownership()
    {
        var first = await _harness.ActivateAsync("activation-1", "artifact-1");
        _harness.ResetCalls();

        var noOp = await _harness.ActivateAsync("activation-2", "artifact-1", expectedRevision: first.Slot.Revision, source: Importer);
        Assert.True(noOp.Succeeded);
        Assert.Equal(WorkflowActivationOutcome.AlreadyActive, noOp.Outcome);
        Assert.Empty(_harness.Calls);

        var takeover = await _harness.ActivateAsync(
            "activation-2",
            "artifact-1",
            expectedRevision: first.Slot.Revision,
            source: Importer,
            intent: WorkflowActivationOwnershipIntent.TakeOver);
        Assert.True(takeover.Succeeded);
        Assert.Equal("activation-2", takeover.Slot.ActiveActivationId);
        Assert.Equal(WorkflowActivationSource.ArtifactReconciliationKind, takeover.Slot.Source!.Kind);
    }

    [Fact]
    public async Task Same_artifact_of_another_version_replaces_active_reference()
    {
        var first = await _harness.ActivateAsync("activation-1", "artifact-1");
        var command = await _harness.CommandAsync("activation-2", "artifact-1", expectedRevision: first.Slot.Revision);

        var updated = await _harness.Coordinator.ActivateAsync(command with { Reference = command.Reference with { DefinitionVersionId = "version-2" } });

        Assert.Equal((WorkflowActivationOutcome.Activated, "activation-1"), (updated.Outcome, updated.ReplacedActivationId));
        Assert.Equal("version-2", updated.Reference!.DefinitionVersionId);
        await _harness.AssertRetiredAsync("activation-1", WorkflowActivationSwitchRules.ReplacedRetireReason);
    }

    [Fact]
    public async Task Same_artifact_with_updated_activity_presentation_replaces_active_reference()
    {
        var first = await _harness.ActivateAsync("activation-1", "artifact-1");
        _harness.ResetCalls();

        var command = await _harness.CommandAsync("activation-2", "artifact-1", expectedRevision: first.Slot.Revision);
        command = command with
        {
            Reference = command.Reference with
            {
                ActivityPresentation = [new WorkflowExecutableActivityPresentationRecord("node-start", "Crony", "Renamed trigger")]
            }
        };

        var updated = await _harness.Coordinator.ActivateAsync(command);

        Assert.True(updated.Succeeded);
        Assert.Equal(WorkflowActivationOutcome.Activated, updated.Outcome);
        Assert.Equal("activation-1", updated.ReplacedActivationId);
        Assert.Equal("activation-2", updated.Slot.ActiveActivationId);
        var presentation = Assert.Single(updated.Reference!.ActivityPresentation);
        Assert.Equal(("node-start", "Crony", "Renamed trigger"), (presentation.ExecutableNodeId, presentation.DisplayName, presentation.Description));
        await _harness.AssertRetiredAsync("activation-1", WorkflowActivationSwitchRules.ReplacedRetireReason);
        await _harness.AssertLiveAsync("activation-2");
    }

    [Fact]
    public async Task Stale_slot_revision_cleans_candidate_state_and_returns_conflict()
    {
        var incumbent = await _harness.ActivateAsync("incumbent", "artifact-1");

        var result = await _harness.ActivateAsync("candidate", "artifact-2", expectedRevision: 0);

        Assert.False(result.Succeeded);
        Assert.Equal(WorkflowActivationOutcome.Conflict, result.Outcome);
        Assert.Equal(WorkflowActivationConflict.RevisionMismatch, result.Conflict);
        Assert.Equal("incumbent", result.Slot.ActiveActivationId);
        Assert.Equal(incumbent.Slot.Revision, result.Slot.Revision);
        await _harness.AssertDiscardedAsync("candidate", servingInstead: "incumbent");
    }

    [Fact]
    public async Task Foreign_owner_refusal_does_not_replace_the_incumbent()
    {
        var incumbent = await _harness.ActivateAsync("published", "artifact-1", source: WorkflowActivationSource.Publishing);

        var result = await _harness.ActivateAsync("imported", "artifact-2", expectedRevision: incumbent.Slot.Revision, source: Importer);

        Assert.False(result.Succeeded);
        Assert.Equal(WorkflowActivationConflict.ForeignSource, result.Conflict);
        Assert.Equal("published", result.Slot.ActiveActivationId);
        await _harness.AssertDiscardedAsync("imported", servingInstead: "published");
    }

    [Theory]
    [InlineData(WorkflowActivationStep.ProjectionPreparation)]
    [InlineData(WorkflowActivationStep.SlotTransition)]
    [InlineData(WorkflowActivationStep.TriggerObserverNotification)]
    public async Task A_failure_is_reported_at_its_step_and_compensated(WorkflowActivationStep step)
    {
        var incumbent = await _harness.ActivateAsync("incumbent", "artifact-1");
        _harness.FailAt(step);

        var result = await _harness.ActivateAsync("candidate", "artifact-2", expectedRevision: incumbent.Slot.Revision);

        Assert.Equal(WorkflowActivationOutcome.Failed, result.Outcome);
        Assert.Equal(step, result.FailedStep);
        Assert.NotNull(result.Diagnostic);
        Assert.Null(result.CompensationDiagnostic);
        Assert.Equal("incumbent", result.Slot.ActiveActivationId);
        await _harness.AssertDiscardedAsync("candidate", servingInstead: "incumbent");
        await _harness.AssertLiveAsync("incumbent");
    }

    /// <summary>
    /// The direction that would look like a failure: the switch committed, and only its answer was lost. Discarding the
    /// candidate is refused because it serves, so the call reports what committed, naming the activation it replaced.
    /// </summary>
    [Fact]
    public async Task Switch_that_commits_and_then_throws_is_reported_activated_rather_than_compensated()
    {
        var incumbent = await _harness.ActivateAsync("incumbent", "artifact-1");
        _harness.Switch.ThrowAfterActivate = new InvalidOperationException("connection lost after commit");
        _harness.ResetCalls();

        var result = await _harness.ActivateAsync("candidate", "artifact-2", expectedRevision: incumbent.Slot.Revision);

        Assert.Equal(WorkflowActivationOutcome.Activated, result.Outcome);
        Assert.Equal("incumbent", result.ReplacedActivationId);
        Assert.Equal("candidate", result.Slot.ActiveActivationId);
        Assert.Equal(["lease", "reference:save", "projection:prepare", "switch:activate", "reference:retire", "switch:discard", "observer"], _harness.Calls);
        Assert.Equal(["candidate"], await _harness.ServingAsync());
        Assert.Equal("candidate", _harness.HostServing);
        await _harness.AssertLiveAsync("candidate");
        await _harness.AssertRetiredAsync("incumbent", WorkflowActivationSwitchRules.ReplacedRetireReason);
    }

    /// <summary>
    /// A trigger observer cannot undo what committed either: one that fails after the lost answer is logged, and the
    /// activation is reported as it stands.
    /// </summary>
    [Fact]
    public async Task A_switch_whose_answer_was_lost_stands_when_a_trigger_observer_fails()
    {
        var incumbent = await _harness.ActivateAsync("incumbent", "artifact-1");
        _harness.Switch.ThrowAfterActivate = new InvalidOperationException("connection lost after commit");
        _harness.Observer.ThrowOnce = true;

        var result = await _harness.ActivateAsync("candidate", "artifact-2", expectedRevision: incumbent.Slot.Revision);

        Assert.Equal(WorkflowActivationOutcome.Activated, result.Outcome);
        Assert.Equal("incumbent", result.ReplacedActivationId);
        Assert.Equal("candidate", await _harness.SlotActivationAsync());
        Assert.Equal("candidate", _harness.HostServing);
        Assert.False(_harness.Observer.ThrowOnce);
        Assert.DoesNotContain("switch:revert", _harness.Calls);
    }

    [Fact]
    public async Task Failed_activation_can_resume_its_exact_retired_reference_on_a_later_attempt()
    {
        _harness.Observer.ThrowOnce = true;

        var failed = await _harness.ActivateAsync("candidate", "artifact-1");
        Assert.False(failed.Succeeded);
        await _harness.AssertRetiredAsync("candidate", WorkflowActivationSwitchRules.NotServingRetireReason);

        _harness.ResetCalls();
        var retry = await _harness.CommandAsync("candidate", "artifact-1", expectedRevision: await _harness.RevisionAsync());
        retry = retry with
        {
            Reference = retry.Reference with
            {
                CreatedAt = Now.AddMinutes(5),
                PublishedAt = Now.AddMinutes(5)
            }
        };
        var recovered = await _harness.Coordinator.ActivateAsync(retry);

        Assert.Equal(WorkflowActivationOutcome.Activated, recovered.Outcome);
        Assert.DoesNotContain("reference:save", _harness.Calls);
        var restored = await _harness.FindReferenceAsync("candidate");
        Assert.Null(restored.DeletedAt);
        Assert.Null(restored.DeletedReason);
        Assert.Equal(Now, restored.CreatedAt);
        Assert.Equal(Now, restored.PublishedAt);
    }

    [Fact]
    public async Task Failed_activation_reference_is_not_reused_or_mutated_for_a_different_payload()
    {
        _harness.Observer.ThrowOnce = true;
        _ = await _harness.ActivateAsync("candidate", "artifact-1");

        var conflict = await _harness.ActivateAsync("candidate", "artifact-2");

        Assert.False(conflict.Succeeded);
        Assert.Equal(WorkflowActivationStep.SourceReferenceMint, conflict.FailedStep);
        Assert.Contains("different activation payload", conflict.Diagnostic!, StringComparison.Ordinal);
        var original = await _harness.FindReferenceAsync("candidate");
        Assert.Equal("artifact-1", original.ArtifactId);
        Assert.Equal(WorkflowActivationSwitchRules.NotServingRetireReason, original.DeletedReason);
    }

    [Fact]
    public async Task Duplicate_create_race_does_not_retire_a_different_winning_reference()
    {
        var winner = _harness.ActivationReference("candidate", "artifact-2");
        _harness.References.ConcurrentCreateWinner = winner;

        var conflict = await _harness.ActivateAsync("candidate", "artifact-1");

        Assert.False(conflict.Succeeded);
        Assert.Equal(WorkflowActivationStep.SourceReferenceMint, conflict.FailedStep);
        Assert.Contains("different activation payload", conflict.Diagnostic!, StringComparison.Ordinal);
        var current = await _harness.FindReferenceAsync("candidate");
        Assert.Equal("artifact-2", current.ArtifactId);
        Assert.Null(current.DeletedAt);
        Assert.DoesNotContain("reference:retire", _harness.Calls);
    }

    [Fact]
    public async Task Duplicate_create_race_reuses_the_same_winning_reference()
    {
        var winner = _harness.ActivationReference("candidate", "artifact-1");
        _harness.References.ConcurrentCreateWinner = winner;

        var activated = await _harness.ActivateAsync("candidate", "artifact-1");

        Assert.Equal(WorkflowActivationOutcome.Activated, activated.Outcome);
        Assert.True(WorkflowExecutableSourceReferenceComparer.SameSnapshot(winner, await _harness.FindReferenceAsync("candidate")));
    }

    /// <summary>
    /// Another payload's reference took the candidate's id after the revert read it. The revert reads it again, finds it is
    /// not the candidate's own, and leaves it live, as the EF switch's transaction does when it loses that race.
    /// </summary>
    [Fact]
    public async Task Compensation_does_not_retire_a_reference_replaced_after_ownership_check()
    {
        _harness.Observer.ThrowOnce = true;
        var winner = _harness.ActivationReference("candidate", "artifact-2");
        _harness.References.ReplaceBeforeTryRetire = winner;

        var failed = await _harness.ActivateAsync("candidate", "artifact-1");

        Assert.Equal(WorkflowActivationStep.TriggerObserverNotification, failed.FailedStep);
        Assert.Null(failed.CompensationDiagnostic);
        var current = await _harness.FindReferenceAsync("candidate");
        Assert.Equal("artifact-2", current.ArtifactId);
        Assert.Null(current.DeletedAt);
    }

    /// <summary>
    /// A trigger observer fails after the switch, and the slot has moved on before the revert: the revert is refused and
    /// changes nothing, and the failure says so rather than claiming the slot was handed back.
    /// </summary>
    [Fact]
    public async Task Compensation_failure_is_reported_without_masking_the_original_failure()
    {
        var incumbent = await _harness.ActivateAsync("incumbent", "artifact-1");
        _harness.Observer.ThrowOnce = true;
        _harness.Switch.RefuseRevert = true;

        var result = await _harness.ActivateAsync("candidate", "artifact-2", expectedRevision: incumbent.Slot.Revision);

        Assert.Equal(WorkflowActivationStep.TriggerObserverNotification, result.FailedStep);
        Assert.Contains("observer projection failed", result.Diagnostic!, StringComparison.Ordinal);
        Assert.Contains("Authority compensation failed", result.CompensationDiagnostic!, StringComparison.Ordinal);
        Assert.Equal(["candidate"], await _harness.ServingAsync());
    }

    [Fact]
    public async Task Deactivation_removes_serving_projection_and_is_idempotent()
    {
        var activated = await _harness.ActivateAsync("activation-1", "artifact-1");
        _harness.ResetCalls();

        var result = await _harness.DeactivateAsync(activated.Slot.Revision);

        Assert.Equal(WorkflowActivationOutcome.Deactivated, result.Outcome);
        Assert.Null(result.Slot.ActiveActivationId);
        Assert.Empty(await _harness.ServingAsync());
        await _harness.AssertRetiredAsync("activation-1", WorkflowActivationSwitchRules.UnpublishedRetireReason);
        Assert.Equal(["switch:deactivate", "reference:retire", "observer"], _harness.Calls);
        Assert.Equal("definition-1", _harness.Observer.LastSnapshot?.DefinitionId);

        var repeat = await _harness.DeactivateAsync(result.Slot.Revision);
        Assert.Equal(WorkflowActivationOutcome.AlreadyInactive, repeat.Outcome);
    }

    [Fact]
    public async Task Deactivation_whose_switch_fails_changes_nothing()
    {
        var activated = await _harness.ActivateAsync("activation-1", "artifact-1");
        _harness.Switch.ThrowOnDeactivate = new InvalidOperationException("projection removal failed");

        var result = await _harness.DeactivateAsync(activated.Slot.Revision);

        Assert.Equal(WorkflowActivationOutcome.Failed, result.Outcome);
        Assert.Equal(WorkflowActivationStep.SlotTransition, result.FailedStep);
        Assert.Equal("activation-1", result.Slot.ActiveActivationId);
        Assert.Equal(["activation-1"], await _harness.ServingAsync());
    }

    [Fact]
    public async Task A_database_that_is_away_for_a_moment_is_thrown_to_the_caller_who_can_ask_again()
    {
        var first = await _harness.ActivateAsync("activation-1", "artifact-1");

        _harness.Switch.ThrowOnActivate = new TimeoutException();
        await Assert.ThrowsAsync<TimeoutException>(async () => await _harness.ActivateAsync("activation-2", "artifact-2", expectedRevision: first.Slot.Revision));
        await _harness.AssertDiscardedAsync("activation-2", servingInstead: "activation-1");

        var second = await _harness.ActivateAsync("activation-2", "artifact-2", expectedRevision: first.Slot.Revision);
        Assert.Equal(WorkflowActivationOutcome.Activated, second.Outcome);

        _harness.Switch.ThrowOnDeactivate = new TimeoutException();
        await Assert.ThrowsAsync<TimeoutException>(async () => await _harness.DeactivateAsync(second.Slot.Revision));
        Assert.Equal(["activation-2"], await _harness.ServingAsync());
        await _harness.AssertLiveAsync("activation-2");
    }

    [Fact]
    public async Task Deactivation_whose_observer_fails_restores_the_activation()
    {
        var activated = await _harness.ActivateAsync("activation-1", "artifact-1");
        _harness.Observer.ThrowOnce = true;

        var result = await _harness.DeactivateAsync(activated.Slot.Revision);

        Assert.Equal(WorkflowActivationStep.TriggerObserverNotification, result.FailedStep);
        Assert.Null(result.CompensationDiagnostic);
        Assert.Equal("activation-1", result.Slot.ActiveActivationId);
        Assert.Equal(["activation-1"], await _harness.ServingAsync());
    }

    [Fact]
    public async Task Cancellation_is_not_converted_to_a_compensated_failure()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var command = await _harness.CommandAsync("activation-1", "artifact-1");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await _harness.Coordinator.ActivateAsync(command, cancellation.Token));
        Assert.Empty(_harness.Calls);
    }

    [Fact]
    public async Task Cancellation_during_preparation_is_rethrown_at_the_boundary()
    {
        using var cancellation = new CancellationTokenSource();
        _harness.Projections.CancelBeforeThrow = cancellation;

        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await _harness.Coordinator.ActivateAsync(await _harness.CommandAsync("activation-1", "artifact-1"), cancellation.Token));
        Assert.Contains("reference:save", _harness.Calls);
        Assert.DoesNotContain("switch:activate", _harness.Calls);
    }

    [Fact]
    public async Task Cancellation_after_source_reference_save_retires_the_candidate_reference()
    {
        using var cancellation = new CancellationTokenSource();
        _harness.References.CancelAfterSave = cancellation;

        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await _harness.Coordinator.ActivateAsync(await _harness.CommandAsync("activation-1", "artifact-1"), cancellation.Token));

        Assert.Null(await _harness.SlotActivationAsync());
        await _harness.AssertRetiredAsync("activation-1", WorkflowActivationSwitchRules.NotServingRetireReason);
    }

    [Fact]
    public async Task Cancellation_after_projection_preparation_removes_candidate_projection()
    {
        using var cancellation = new CancellationTokenSource();
        _harness.Projections.CancelAfterPrepare = cancellation;

        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await _harness.Coordinator.ActivateAsync(await _harness.CommandAsync("activation-1", "artifact-1"), cancellation.Token));

        Assert.Null(await _harness.SlotActivationAsync());
        await _harness.AssertDiscardedAsync("activation-1");
    }

    /// <summary>
    /// A switch cancelled before it commits changes nothing, so the candidate is discarded and the cancellation rethrown,
    /// not reported as a failure.
    /// </summary>
    [Fact]
    public async Task Cancellation_inside_a_switch_that_did_not_commit_discards_the_candidate()
    {
        var incumbent = await _harness.ActivateAsync("incumbent", "artifact-1");
        using var cancellation = new CancellationTokenSource();
        _harness.Switch.CancelBeforeActivate = cancellation;

        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await _harness.Coordinator.ActivateAsync(await _harness.CommandAsync("candidate", "artifact-2", expectedRevision: incumbent.Slot.Revision), cancellation.Token));

        Assert.Equal("incumbent", await _harness.SlotActivationAsync());
        await _harness.AssertDiscardedAsync("candidate", servingInstead: "incumbent");
    }

    /// <summary>
    /// Once the switch commits, the activation stands: serving and the observers do not see the caller's cancellation, the
    /// call reports what committed, and nothing hands the slot back, as nothing would if the process stopped there.
    /// Handing it back is what left another node's activation not serving.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancellation_after_the_switch_commits_leaves_the_activation_activated(bool duringObserverNotification)
    {
        var incumbent = await _harness.ActivateAsync("incumbent", "artifact-1");
        using var cancellation = new CancellationTokenSource();
        if (duringObserverNotification)
            _harness.Observer.CancelAfterCall = cancellation;
        else
            _harness.Switch.CancelAfterActivate = cancellation;

        var result = await _harness.Coordinator.ActivateAsync(
            await _harness.CommandAsync("candidate", "artifact-2", expectedRevision: incumbent.Slot.Revision), cancellation.Token);

        Assert.Equal((WorkflowActivationOutcome.Activated, "incumbent"), (result.Outcome, result.ReplacedActivationId));
        Assert.Equal("candidate", await _harness.SlotActivationAsync());
        Assert.Equal(["candidate"], await _harness.ServingAsync());
        Assert.Equal("candidate", _harness.HostServing);
        await _harness.AssertLiveAsync("candidate");
        await _harness.AssertRetiredAsync("incumbent", WorkflowActivationSwitchRules.ReplacedRetireReason);
        Assert.DoesNotContain("switch:revert", _harness.Calls);
    }

    /// <summary>
    /// A refusal is known not to have committed, so it is answered as one, discarding the candidate, before a cancellation
    /// that arrived meanwhile is honoured (#2274).
    /// </summary>
    [Fact]
    public async Task A_refused_switch_is_compensated_before_a_cancellation_is_honoured()
    {
        var incumbent = await _harness.ActivateAsync("incumbent", "artifact-1");
        using var cancellation = new CancellationTokenSource();
        _harness.Switch.CancelAfterActivate = cancellation;

        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await _harness.Coordinator.ActivateAsync(await _harness.CommandAsync("candidate", "artifact-2", expectedRevision: 0), cancellation.Token));

        Assert.Equal(incumbent.Slot.Revision, await _harness.RevisionAsync());
        await _harness.AssertDiscardedAsync("candidate", servingInstead: "incumbent");
    }

    /// <summary>
    /// A deactivation that committed is finished whenever the caller cancels: a host that stopped at the commit would go on
    /// serving a workflow the slot no longer names, and a second unpublish finds the slot empty and leaves it serving.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancellation_after_the_deactivation_commits_leaves_the_slot_empty(bool duringObserverNotification)
    {
        var activated = await _harness.ActivateAsync("activation-1", "artifact-1");
        using var cancellation = new CancellationTokenSource();
        if (duringObserverNotification)
            _harness.Observer.CancelAfterCall = cancellation;
        else
            _harness.Switch.CancelAfterDeactivate = cancellation;

        var result = await _harness.DeactivateAsync(activated.Slot.Revision, cancellation.Token);

        Assert.Equal(WorkflowActivationOutcome.Deactivated, result.Outcome);
        Assert.Null(await _harness.SlotActivationAsync());
        Assert.Empty(await _harness.ServingAsync());
        Assert.Null(_harness.HostServing);
    }

    [Fact]
    public async Task Cancellation_inside_a_deactivation_that_did_not_commit_changes_nothing()
    {
        var activated = await _harness.ActivateAsync("activation-1", "artifact-1");
        using var cancellation = new CancellationTokenSource();
        _harness.Switch.CancelBeforeDeactivate = cancellation;

        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await _harness.DeactivateAsync(activated.Slot.Revision, cancellation.Token));

        Assert.Equal("activation-1", await _harness.SlotActivationAsync());
        Assert.Equal(["activation-1"], await _harness.ServingAsync());
        Assert.Equal("activation-1", _harness.HostServing);
        await _harness.AssertLiveAsync("activation-1");
    }

    public static TheoryData<string, string> Owners => new()
    {
        { "publishing", "Unpublish the slot" },
        { "artifact reconciliation", "removing the artifact from its mounted set does not" }
    };

    /// <summary>
    /// A slot whose activation is missing from a store, which only a fault or a manual change leaves, cannot be repaired.
    /// Nothing builds on it: the same-artifact request, a replacement and a check that it serves all fail naming the remedy
    /// for the slot's owner, and nothing is repaired. Only Publishing deactivates a slot; the artifact reconciler never does.
    /// </summary>
    [Theory]
    [MemberData(nameof(Owners))]
    public async Task A_slot_whose_activation_cannot_be_repaired_is_reported_with_its_owners_remedy(string owner, string remedy)
    {
        var source = owner == "publishing" ? WorkflowActivationSource.Publishing : Importer;
        var first = await _harness.ActivateAsync("activation-1", "artifact-1", source: source);
        var slot = await _harness.NameActivationWithoutProjectionAsync("activation-2", "artifact-2", first.Slot.Revision, source);
        _harness.ResetCalls();

        WorkflowActivationResult[] results =
        [
            await _harness.ActivateAsync("activation-2", "artifact-2", slot.Revision, source),
            await _harness.ActivateAsync("activation-3", "artifact-3", slot.Revision, source),
            await _harness.Coordinator.EnsureServingAsync("definition-1", "default")
        ];

        Assert.All(results, result =>
        {
            Assert.Equal(WorkflowActivationOutcome.Failed, result.Outcome);
            Assert.Contains(remedy, result.Diagnostic, StringComparison.Ordinal);
        });
        Assert.DoesNotContain("switch:repair", _harness.Calls);
        Assert.Equal(["activation-1"], await _harness.ServingAsync());
    }

    [Fact]
    public async Task Ensuring_a_serving_activation_serves_reports_it_already_active_and_writes_nothing()
    {
        await _harness.ActivateAsync("activation-1", "artifact-1");
        _harness.ResetCalls();

        var ensured = await _harness.Coordinator.EnsureServingAsync("definition-1", "default");

        Assert.Equal(WorkflowActivationOutcome.AlreadyActive, ensured.Outcome);
        Assert.Null(ensured.ReplacedActivationId);
        Assert.DoesNotContain(_harness.Calls, call => call.StartsWith("switch:", StringComparison.Ordinal));
    }

    private sealed class Harness
    {
        private readonly EngineServing _serving = new();
        private readonly InMemoryWorkflowExecutableStore _executables = new();
        private readonly HashSet<string> _activations = [];

        public Harness(ActivationChannelOptions? activationChannelOptions = null)
        {
            References = new(new InMemoryWorkflowExecutableSourceReferenceStore(), Calls);
            Projections = new(Bindings, Calls);
            Observer = new(Calls);
            Switch = new(new PublicationActivationSwitch(Authority, References, new FakeTimeProvider(Now),
                reservationState: null, reservationAccess: null, reservationPolicies: [], triggerBindingStore: Bindings), Calls);
            Coordinator = CreateCoordinator(activationChannelOptions);
        }

        public List<string> Calls { get; } = [];
        public InMemoryWorkflowActivationAuthority Authority { get; } = new();
        public InMemoryWorkflowTriggerBindingStore Bindings { get; } = new();
        public RecordingReferenceStore References { get; }
        public RecordingProjections Projections { get; }
        public RecordingObserver Observer { get; }
        public RecordingSwitch Switch { get; }
        public EngineActivationCoordinator Coordinator { get; private set; }

        public void ConfigureChannelPolicy(ActivationChannelOptions options) => Coordinator = CreateCoordinator(options);

        private EngineActivationCoordinator CreateCoordinator(ActivationChannelOptions? options) => new(
            Authority,
            Switch,
            References,
            new RecordingLease(Calls),
            _executables,
            Projections,
            _serving,
            new FakeTimeProvider(Now),
            channels: options,
            triggerObservers: [Observer])
        {
            ActivityRegistry = FixtureActivityRegistry(EngineHostCapabilities.All)
        };

        public void ResetCalls() => Calls.Clear();

        /// <summary>Makes the next activation fail at <paramref name="step"/>, before or after its switch commits.</summary>
        public void FailAt(WorkflowActivationStep step)
        {
            switch (step)
            {
                case WorkflowActivationStep.ProjectionPreparation: Projections.Failure = new InvalidOperationException("projection unavailable"); break;
                case WorkflowActivationStep.SlotTransition: Switch.ThrowOnActivate = new InvalidOperationException("switch unavailable"); break;
                case WorkflowActivationStep.TriggerObserverNotification: Observer.ThrowOnce = true; break;
                default: throw new ArgumentOutOfRangeException(nameof(step));
            }
        }

        public WorkflowExecutableSourceReference ActivationReference(string activationId, string artifactId) =>
            Reference(artifactId) with
            {
                SourceReferenceId = WorkflowActivationReferenceIdentity.Create(activationId),
                ActivationId = activationId,
                SlotId = SlotId
            };

        /// <summary>The command for an artifact the executable store holds, as a publish stores it before it activates.</summary>
        public async Task<WorkflowActivationCommand> CommandAsync(
            string activationId,
            string artifactId,
            WorkflowActivationSource? source = null,
            long expectedRevision = 0,
            WorkflowActivationOwnershipIntent intent = WorkflowActivationOwnershipIntent.RespectExistingOwner,
            string slotName = "default")
        {
            var executable = Executable(artifactId);
            await _executables.SaveAsync(executable);
            _activations.Add(activationId);
            return new(executable, Reference(artifactId), slotName, activationId, source ?? WorkflowActivationSource.Publishing, expectedRevision, intent);
        }

        public async ValueTask<WorkflowActivationResult> ActivateAsync(
            string activationId,
            string artifactId,
            long expectedRevision = 0,
            WorkflowActivationSource? source = null,
            WorkflowActivationOwnershipIntent intent = WorkflowActivationOwnershipIntent.RespectExistingOwner,
            string slotName = "default") =>
            await Coordinator.ActivateAsync(await CommandAsync(activationId, artifactId, source, expectedRevision, intent, slotName));

        public ValueTask<WorkflowActivationResult> DeactivateAsync(long expectedRevision, CancellationToken cancellationToken = default) =>
            Coordinator.DeactivateAsync(new(Executable("artifact-1"), "default", WorkflowActivationSource.Publishing, expectedRevision), cancellationToken);

        /// <summary>The activations of this harness whose projection is switched on.</summary>
        public async Task<string[]> ServingAsync()
        {
            var serving = new List<string>();
            foreach (var activationId in _activations.Order(StringComparer.Ordinal))
                if (await Bindings.FindActivationStateAsync(activationId) == WorkflowActivationProjectionState.Active)
                    serving.Add(activationId);
            return [.. serving];
        }

        /// <summary>The activation this host serves for the slot, which the switch does not write.</summary>
        public string? HostServing => _serving.Find(SlotId)?.ActivationId;

        public async Task<string?> SlotActivationAsync(string slotName = "default") => (await Authority.FindAsync("definition-1", slotName))?.ActiveActivationId;

        public async Task<long> RevisionAsync() => (await Authority.FindAsync("definition-1", "default"))?.Revision ?? 0;

        public async Task<WorkflowExecutableSourceReference> FindReferenceAsync(string activationId) =>
            await References.FindAsync(WorkflowActivationReferenceIdentity.Create(activationId)) ??
            throw new InvalidOperationException($"Activation '{activationId}' has no source reference.");

        public async Task AssertLiveAsync(string activationId) => Assert.Null((await FindReferenceAsync(activationId)).DeletedAt);

        public async Task AssertRetiredAsync(string activationId, string reason) => Assert.Equal(reason, (await FindReferenceAsync(activationId)).DeletedReason);

        /// <summary>The activation has no projection left and its reference is retired as failed; <paramref name="servingInstead"/> serves alone.</summary>
        public async Task AssertDiscardedAsync(string activationId, string? servingInstead = null)
        {
            Assert.Equal(WorkflowActivationProjectionState.Missing, await Bindings.FindActivationStateAsync(activationId));
            await AssertRetiredAsync(activationId, WorkflowActivationSwitchRules.NotServingRetireReason);
            Assert.Equal(servingInstead is null ? [] : [servingInstead], await ServingAsync());
            Assert.Equal(servingInstead, HostServing);
        }

        /// <summary>A slot that names an activation that has no projection, as only a fault or a manual change leaves one.</summary>
        public async Task<WorkflowActivationSlot> NameActivationWithoutProjectionAsync(string activationId, string artifactId, long expectedRevision, WorkflowActivationSource? source = null)
        {
            await _executables.SaveAsync(Executable(artifactId));
            _activations.Add(activationId);
            await References.SaveAsync(ActivationReference(activationId, artifactId));
            var transition = await Authority.TryActivateAsync(new("definition-1", "default", activationId, source ?? WorkflowActivationSource.Publishing, expectedRevision, Now));
            Assert.True(transition.Succeeded);
            return transition.Slot;
        }

        private static readonly string SlotId = WorkflowActivationSlotIdentity.Create("definition-1", "default");

        private static WorkflowExecutableSourceReference Reference(string artifactId) => new(
            SourceReferenceId: "caller-reference",
            ArtifactId: artifactId,
            SourceKind: "workflow-definition-version",
            SourceId: "version-1",
            SourceVersion: "1.0.0",
            DefinitionId: "definition-1",
            DefinitionVersionId: "version-1",
            ArtifactVersion: "1.0.0",
            CreatedAt: Now,
            PublishedAt: Now,
            Scope: WorkflowExecutableReferenceScope.Published,
            TenantId: "tenant-a");

        private static WorkflowExecutable Executable(string artifactId) => new(
            new WorkflowExecutableIdentity(artifactId, "definition-1", "version-1", "1.0.0", "sha256:" + artifactId),
            WriteLine("node-start", Literal("text", artifactId)),
            Now,
            new Dictionary<string, string>(),
            IncidentStrategyBuiltIns.FaultReference);
    }

    private sealed class RecordingLease(List<string> calls) : IWorkflowExecutableRootWriteLeaseManager
    {
        public async ValueTask ExecuteAsync(string artifactId, string leaseId, Func<CancellationToken, ValueTask> write, CancellationToken cancellationToken = default)
        {
            calls.Add("lease");
            await write(cancellationToken);
        }
    }

    /// <summary>The in-memory switch, recording each operation and failing or cancelling where a test asks.</summary>
    private sealed class RecordingSwitch(IWorkflowActivationSwitch inner, List<string> calls) : ForwardingActivationSwitch(inner)
    {
        public Exception? ThrowOnActivate { get; set; }
        public Exception? ThrowAfterActivate { get; set; }
        public CancellationTokenSource? CancelBeforeActivate { get; set; }
        public CancellationTokenSource? CancelAfterActivate { get; set; }
        public bool RefuseRevert { get; set; }
        public Exception? ThrowOnDeactivate { get; set; }
        public CancellationTokenSource? CancelBeforeDeactivate { get; set; }
        public CancellationTokenSource? CancelAfterDeactivate { get; set; }

        public override async ValueTask<WorkflowActivationTransition> TryActivateAsync(WorkflowActivationSlotRequest request, CancellationToken cancellationToken = default)
        {
            calls.Add("switch:activate");
            if (Take(ThrowOnActivate, value => ThrowOnActivate = value) is { } failure)
                throw failure;
            Cancel(CancelBeforeActivate, value => CancelBeforeActivate = value, cancellationToken);
            var transition = await base.TryActivateAsync(request, cancellationToken);
            if (Take(ThrowAfterActivate, value => ThrowAfterActivate = value) is { } committedFailure)
                throw committedFailure;
            if (Take(CancelAfterActivate, value => CancelAfterActivate = value) is { } cancellation)
                await cancellation.CancelAsync();
            return transition;
        }

        public override ValueTask<bool> TryRevertAsync(WorkflowActivationRevert revert, CancellationToken cancellationToken = default)
        {
            calls.Add("switch:revert");
            return RefuseRevert ? ValueTask.FromResult(false) : base.TryRevertAsync(revert, cancellationToken);
        }

        public override async ValueTask<WorkflowActivationTransition> TryDeactivateAsync(WorkflowDeactivationSlotRequest request, IReadOnlyCollection<string> alsoServing, CancellationToken cancellationToken = default)
        {
            calls.Add("switch:deactivate");
            if (Take(ThrowOnDeactivate, value => ThrowOnDeactivate = value) is { } failure)
                throw failure;
            Cancel(CancelBeforeDeactivate, value => CancelBeforeDeactivate = value, cancellationToken);
            var transition = await base.TryDeactivateAsync(request, alsoServing, cancellationToken);
            Cancel(CancelAfterDeactivate, value => CancelAfterDeactivate = value, cancellationToken);
            return transition;
        }

        public override ValueTask<bool> TryDiscardAsync(string activationId, CancellationToken cancellationToken = default)
        {
            calls.Add("switch:discard");
            return base.TryDiscardAsync(activationId, cancellationToken);
        }

        public override ValueTask<bool> TryRepairAsync(WorkflowActivationSlot slot, IReadOnlyCollection<string> alsoServing, CancellationToken cancellationToken = default)
        {
            calls.Add("switch:repair");
            return base.TryRepairAsync(slot, alsoServing, cancellationToken);
        }

        private static T? Take<T>(T? value, Action<T?> clear) where T : class
        {
            clear(null);
            return value;
        }

        /// <summary>Cancels <paramref name="source"/>, once, and throws the cancellation the call then observes.</summary>
        private static void Cancel(CancellationTokenSource? source, Action<CancellationTokenSource?> clear, CancellationToken cancellationToken)
        {
            if (Take(source, clear) is not { } cancellation)
                return;
            cancellation.Cancel();
            throw new OperationCanceledException(cancellationToken);
        }
    }

    /// <summary>The trigger-binding store, recording each prepared projection and failing or cancelling where a test asks.</summary>
    private sealed class RecordingProjections(IWorkflowTriggerBindingStore inner, List<string> calls) : IWorkflowTriggerBindingStore
    {
        public Exception? Failure { get; set; }
        public CancellationTokenSource? CancelBeforeThrow { get; set; }
        public CancellationTokenSource? CancelAfterPrepare { get; set; }

        public async ValueTask PrepareActivationAsync(string activationId, IReadOnlyCollection<WorkflowTriggerBinding> bindings, CancellationToken cancellationToken = default)
        {
            calls.Add("projection:prepare");
            if (CancelBeforeThrow is { } beforeSource)
            {
                await beforeSource.CancelAsync();
                throw new OperationCanceledException(cancellationToken);
            }
            if (Failure is { } failure)
            {
                Failure = null;
                throw failure;
            }

            await inner.PrepareActivationAsync(activationId, bindings, cancellationToken);
            if (CancelAfterPrepare is { } afterSource)
            {
                CancelAfterPrepare = null;
                await afterSource.CancelAsync();
                throw new OperationCanceledException(cancellationToken);
            }
        }

        public ValueTask<WorkflowTriggerBinding> SaveAsync(WorkflowTriggerBinding binding, CancellationToken cancellationToken = default) => inner.SaveAsync(binding, cancellationToken);
        public ValueTask<WorkflowTriggerBindingPage> ListByActivationAsync(WorkflowTriggerBindingActivationPageQuery query, CancellationToken cancellationToken = default) => inner.ListByActivationAsync(query, cancellationToken);
        public ValueTask ActivateAsync(string activationId, string? replacedActivationId, CancellationToken cancellationToken = default) => inner.ActivateAsync(activationId, replacedActivationId, cancellationToken);
        public ValueTask<WorkflowActivationProjectionState> FindActivationStateAsync(string activationId, CancellationToken cancellationToken = default) => inner.FindActivationStateAsync(activationId, cancellationToken);
        public ValueTask<IReadOnlyCollection<string>> ListServingActivationIdsAsync(string slotId, CancellationToken cancellationToken = default) => inner.ListServingActivationIdsAsync(slotId, cancellationToken);
        public ValueTask DeleteByActivationAsync(string activationId, CancellationToken cancellationToken = default) => inner.DeleteByActivationAsync(activationId, cancellationToken);
        public ValueTask<int> DeleteByArtifactAsync(string artifactId, CancellationToken cancellationToken = default) => inner.DeleteByArtifactAsync(artifactId, cancellationToken);
        public ValueTask<WorkflowTriggerBindingPage> ListByStimulusAsync(WorkflowTriggerBindingPageQuery query, CancellationToken cancellationToken = default) => inner.ListByStimulusAsync(query, cancellationToken);
        public ValueTask<WorkflowTriggerBindingPage> ListByArtifactAsync(WorkflowTriggerBindingArtifactPageQuery query, CancellationToken cancellationToken = default) => inner.ListByArtifactAsync(query, cancellationToken);
        public ValueTask<WorkflowTriggerBindingPage> ListByStimulusTypeAsync(WorkflowTriggerBindingTypePageQuery query, CancellationToken cancellationToken = default) => inner.ListByStimulusTypeAsync(query, cancellationToken);
    }

    private sealed class RecordingObserver(List<string> calls) : IWorkflowTriggerIndexObserver
    {
        public bool ThrowOnce { get; set; }
        public WorkflowTriggerIndexSnapshot? LastSnapshot { get; private set; }
        public CancellationTokenSource? CancelAfterCall { get; set; }

        public async ValueTask OnTriggersIndexedAsync(WorkflowTriggerIndexSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            LastSnapshot = snapshot;
            calls.Add("observer");
            if (CancelAfterCall is { } source)
            {
                CancelAfterCall = null;
                await source.CancelAsync();
                cancellationToken.ThrowIfCancellationRequested();
            }
            if (ThrowOnce)
            {
                ThrowOnce = false;
                throw new InvalidOperationException("observer projection failed");
            }
        }
    }

    private sealed class RecordingReferenceStore(IWorkflowExecutableSourceReferenceStore inner, List<string> calls) : IWorkflowExecutableSourceReferenceStore
    {
        public CancellationTokenSource? CancelAfterSave { get; set; }
        public WorkflowExecutableSourceReference? ConcurrentCreateWinner { get; set; }
        public WorkflowExecutableSourceReference? ReplaceBeforeTryRetire { get; set; }

        public async ValueTask SaveAsync(WorkflowExecutableSourceReference reference, CancellationToken cancellationToken = default)
        {
            calls.Add("reference:save");
            if (ConcurrentCreateWinner is { } winner)
            {
                ConcurrentCreateWinner = null;
                await inner.SaveAsync(winner, cancellationToken);
                throw new InvalidOperationException("A concurrent source-reference create won.");
            }
            await inner.SaveAsync(reference, cancellationToken);
            if (CancelAfterSave is { } source)
            {
                CancelAfterSave = null;
                await source.CancelAsync();
                throw new OperationCanceledException(cancellationToken);
            }
        }

        public ValueTask<WorkflowExecutableSourceReference?> FindAsync(string sourceReferenceId, CancellationToken cancellationToken = default) => inner.FindAsync(sourceReferenceId, cancellationToken);
        public ValueTask<RuntimeStorePage<WorkflowExecutableSourceReference>> ListByArtifactPageAsync(WorkflowExecutableSourceReferenceArtifactPageQuery query, CancellationToken cancellationToken = default) => inner.ListByArtifactPageAsync(query, cancellationToken);
        public ValueTask<RuntimeStorePage<WorkflowExecutableSourceReference>> ListPageAsync(WorkflowExecutableSourceReferencePageQuery query, CancellationToken cancellationToken = default) => inner.ListPageAsync(query, cancellationToken);
        public ValueTask<IReadOnlyCollection<string>> ListUnreferencedArtifactIdsAsync(WorkflowExecutableArtifactCandidateBatch candidates, DateTimeOffset now, CancellationToken cancellationToken = default) => inner.ListUnreferencedArtifactIdsAsync(candidates, now, cancellationToken);
        public ValueTask<bool> TryRestoreAsync(WorkflowExecutableSourceReference expectedRetiredReference, WorkflowExecutableSourceReference restoredReference, CancellationToken cancellationToken = default) => inner.TryRestoreAsync(expectedRetiredReference, restoredReference, cancellationToken);
        public ValueTask<bool> TryDeleteDoomedAsync(WorkflowExecutableSourceReference expectedDoomedReference, DateTimeOffset now, CancellationToken cancellationToken = default) => inner.TryDeleteDoomedAsync(expectedDoomedReference, now, cancellationToken);
        public ValueTask<IReadOnlyCollection<string>> DeleteExpiredOrRetiredAsync(WorkflowExecutableSourceReferenceCleanupBatch batch, DateTimeOffset now, CancellationToken cancellationToken = default) => inner.DeleteExpiredOrRetiredAsync(batch, now, cancellationToken);

        public ValueTask<bool> RetireAsync(string sourceReferenceId, DateTimeOffset deletedAt, string? reason = null, CancellationToken cancellationToken = default)
        {
            calls.Add("reference:retire");
            return inner.RetireAsync(sourceReferenceId, deletedAt, reason, cancellationToken);
        }

        public async ValueTask<bool> TryRetireAsync(
            WorkflowExecutableSourceReference expectedLiveReference,
            WorkflowExecutableSourceReference retiredReference,
            CancellationToken cancellationToken = default)
        {
            calls.Add("reference:retire");
            if (ReplaceBeforeTryRetire is { } replacement)
            {
                ReplaceBeforeTryRetire = null;
                await inner.SaveAsync(replacement, cancellationToken);
            }

            return await inner.TryRetireAsync(expectedLiveReference, retiredReference, cancellationToken);
        }
    }
}
