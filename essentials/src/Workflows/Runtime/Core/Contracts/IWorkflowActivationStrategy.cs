using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>
/// Decides which runs of a workflow may be active at the same time. A workflow names its strategy by <see cref="Alias"/>;
/// a workflow that names none starts a run for every request.
/// </summary>
/// <remarks>
/// A strategy does not look for active runs itself. It turns a start into a key, and the engine allows one active run per
/// key, tenant and strategy, also when several hosts start one at the same moment. A run holds its key until it completes,
/// faults or is cancelled. Register your own as a singleton of this contract, on every host.
/// </remarks>
public interface IWorkflowActivationStrategy
{
    /// <summary>The stable name that workflows store. Changing it releases every key that active runs hold.</summary>
    string Alias { get; }

    /// <summary>The name an author sees.</summary>
    string DisplayName { get; }

    /// <summary>What the strategy allows, for an author who has to choose one.</summary>
    string Description { get; }

    /// <summary>
    /// Whether a start needs a correlation id. Such a start is refused without one, and a workflow that a schedule or an
    /// HTTP request starts cannot use the strategy, because neither carries one.
    /// </summary>
    bool RequiresCorrelationId { get; }

    /// <summary>The key that at most one active run may hold. Starts with different keys do not affect each other.</summary>
    string GetExclusiveKey(WorkflowActivationContext context);
}
