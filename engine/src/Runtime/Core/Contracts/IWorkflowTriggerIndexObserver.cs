using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>
/// Told when what a slot serves has changed. The host's activation coordinator tells every registered observer after
/// each committed activation and deactivation, so a projection derived from what serves (Studio's workflow library, for
/// one) can refresh without the coordinator depending on its consumer.
/// </summary>
/// <remarks>
/// <para>
/// This is a contribution (fan-in) seam: register implementations with
/// <c>services.TryAddEnumerable(ServiceDescriptor.Scoped&lt;IWorkflowTriggerIndexObserver, MyObserver&gt;())</c>;
/// the coordinator resolves them as <c>IEnumerable&lt;IWorkflowTriggerIndexObserver&gt;</c>. There is no default
/// implementation: a shell without observers is valid.
/// </para>
/// <para>
/// <b>Failure policy:</b> observer exceptions are NOT swallowed. An observer that throws fails the activation or
/// deactivation: the coordinator takes the slot transition back and answers <c>Failed</c>, because a stale projection
/// is not tolerated silently. Keep observer work idempotent so a retried publish converges. After a commit that cannot
/// be undone, the coordinator logs the failure instead of failing: a same-activation winner whose answer was lost.
/// </para>
/// </remarks>
public interface IWorkflowTriggerIndexObserver
{
    /// <summary>
    /// Called after what a slot serves changed. <paramref name="snapshot"/> names the artifact and the definition.
    /// Throwing fails the activation or deactivation that caused the call.
    /// </summary>
    ValueTask OnTriggersIndexedAsync(WorkflowTriggerIndexSnapshot snapshot, CancellationToken cancellationToken = default);
}
