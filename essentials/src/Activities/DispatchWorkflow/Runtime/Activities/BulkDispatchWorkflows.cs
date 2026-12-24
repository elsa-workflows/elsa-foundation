extern alias ActivityContracts;

using System.Globalization;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.DispatchWorkflow.Runtime.Activities;

/// <summary>
/// Starts one child workflow per item (spec 1242). For each item of <see cref="Items"/> it runs the authored
/// <c>DispatchWorkflow</c> in its <c>Dispatch</c> slot once, under its own iteration id and with an iteration scope
/// holding <c>currentItem</c> and <c>currentIndex</c>. It routes each pass by the dispatch outcome: <c>Completed</c>
/// runs the <c>ChildCompleted</c> slot, <c>Faulted</c>, <c>Cancelled</c> and <c>DispatchFailed</c> run the
/// <c>ChildFaulted</c> slot, and <c>Dispatched</c> (the node did not wait) ends the pass. At most
/// <see cref="BulkDispatchWorkflowsConstants.Window"/> passes are open at once, and it completes with <c>Done</c> when
/// every pass has ended.
/// </summary>
/// <remarks>
/// <para>
/// Each pass's dispatch is an ordinary <c>DispatchWorkflow</c> activity execution, so dispatch identity, pinning,
/// resume, cancellation, audit and recovery apply unchanged (FR-004).
/// </para>
/// <para>
/// The workflow's incident strategy handles a fault of the Dispatch node or a slot by default. In the kernel, the author
/// can enable <see cref="RetryFailedItems"/> to hold individual faults for operator retry while other passes continue.
/// </para>
/// </remarks>
[RefusesSecretBinding(nameof(Items), SecretBindingRefusalReason.PersistedByActivity)]
[Activity(BulkDispatchWorkflowsConstants.ActivityType, Icon = "Send")]
[Version("1.1.0")]
[ActivityStructure(BulkDispatchWorkflowsConstants.StructureKind, BulkDispatchWorkflowsConstants.StructureSchemaVersion)]
[ActivityChildSlot(BulkDispatchWorkflowsConstants.DispatchSlotName, BulkDispatchWorkflowsConstants.DispatchSlotProperty,
    BulkDispatchWorkflowsConstants.DispatchSlotDisplayName, ActivityChildSlotCardinalities.Single)]
[ActivityChildSlot(BulkDispatchWorkflowsConstants.ChildCompletedSlotName, BulkDispatchWorkflowsConstants.ChildCompletedSlotProperty,
    BulkDispatchWorkflowsConstants.ChildCompletedSlotDisplayName, ActivityChildSlotCardinalities.Single)]
[ActivityChildSlot(BulkDispatchWorkflowsConstants.ChildFaultedSlotName, BulkDispatchWorkflowsConstants.ChildFaultedSlotProperty,
    BulkDispatchWorkflowsConstants.ChildFaultedSlotDisplayName, ActivityChildSlotCardinalities.Single)]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed partial class BulkDispatchWorkflows : Contracts.CompositeActivity, IActivity, IActivityResult<ActivityUnit>,
    IRuntimeAcceptsRescheduledFaultedChild
{
    public const string ActivityType = BulkDispatchWorkflowsConstants.ActivityType;

    /// <summary>The items; one child workflow is dispatched per item. Evaluated once, then re-read per pass.</summary>
    [ActivityInput(Key = nameof(Items))]
    public object? Items { get; set; }

    [ActivityInput(Key = nameof(RetryFailedItems), DisplayName = "Retry failed items", DefaultValue = "false",
        Description = "Keep faulted item steps pending for an operator to retry while other items continue.")]
    public bool RetryFailedItems { get; set; }

    ValueTask<ActivityTransition> IActivity.ExecuteAsync(ActivityExecutionContext context) =>
        throw new InvalidOperationException("BulkDispatchWorkflows must be invoked through its structural callbacks.");

    private static Slot SelectDestination(IReadOnlyCollection<string> outcomes) =>
        outcomes.Contains(DispatchWorkflowOutcomes.Completed, StringComparer.Ordinal) ? Slot.Completed :
        outcomes.Contains(DispatchWorkflowOutcomes.Faulted, StringComparer.Ordinal) ||
            outcomes.Contains(DispatchWorkflowOutcomes.Cancelled, StringComparer.Ordinal) ||
            outcomes.Contains(DispatchWorkflowOutcomes.DispatchFailed, StringComparer.Ordinal) ? Slot.Faulted : Slot.None;

    private enum Slot { None, Completed, Faulted }

    private static string TooManyItems(int count) =>
        $"BulkDispatchWorkflows received {count.ToString(CultureInfo.InvariantCulture)} items, more than the cap of " +
        $"{BulkDispatchWorkflowsConstants.ItemCap.ToString(CultureInfo.InvariantCulture)}. Split the items into batches and run one bulk dispatch per batch, for example from a sequential ForEach.";
}
