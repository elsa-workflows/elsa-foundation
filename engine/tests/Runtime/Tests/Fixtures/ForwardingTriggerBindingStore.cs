using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Tests.Fixtures;

/// <summary>
/// Forwards every <see cref="IWorkflowTriggerBindingStore"/> operation to <c>inner</c>; a test double derives from it and
/// overrides only the operation it intercepts.
/// </summary>
/// <remarks>
/// Linked into the engine's hosting tests, which record what an activation prepares, and into the runtime's EF Core test
/// projects, whose crash contract holds or fails a preparation.
/// </remarks>
internal abstract class ForwardingTriggerBindingStore(IWorkflowTriggerBindingStore inner) : IWorkflowTriggerBindingStore
{
    public virtual ValueTask<WorkflowTriggerBinding> SaveAsync(WorkflowTriggerBinding binding, CancellationToken cancellationToken = default) =>
        inner.SaveAsync(binding, cancellationToken);

    public virtual ValueTask PrepareActivationAsync(string activationId, IReadOnlyCollection<WorkflowTriggerBinding> bindings, CancellationToken cancellationToken = default) =>
        inner.PrepareActivationAsync(activationId, bindings, cancellationToken);

    public virtual ValueTask<WorkflowTriggerBindingPage> ListByActivationAsync(WorkflowTriggerBindingActivationPageQuery query, CancellationToken cancellationToken = default) =>
        inner.ListByActivationAsync(query, cancellationToken);

    public virtual ValueTask ActivateAsync(string activationId, string? replacedActivationId, CancellationToken cancellationToken = default) =>
        inner.ActivateAsync(activationId, replacedActivationId, cancellationToken);

    public virtual ValueTask<WorkflowActivationProjectionState> FindActivationStateAsync(string activationId, CancellationToken cancellationToken = default) =>
        inner.FindActivationStateAsync(activationId, cancellationToken);

    public virtual ValueTask DeleteByActivationAsync(string activationId, CancellationToken cancellationToken = default) =>
        inner.DeleteByActivationAsync(activationId, cancellationToken);

    public virtual ValueTask<int> DeleteByArtifactAsync(string artifactId, CancellationToken cancellationToken = default) =>
        inner.DeleteByArtifactAsync(artifactId, cancellationToken);

    public virtual ValueTask<WorkflowTriggerBindingPage> ListByStimulusAsync(WorkflowTriggerBindingPageQuery query, CancellationToken cancellationToken = default) =>
        inner.ListByStimulusAsync(query, cancellationToken);

    public virtual ValueTask<WorkflowTriggerBindingPage> ListByArtifactAsync(WorkflowTriggerBindingArtifactPageQuery query, CancellationToken cancellationToken = default) =>
        inner.ListByArtifactAsync(query, cancellationToken);

    public virtual ValueTask<WorkflowTriggerBindingPage> ListByStimulusTypeAsync(WorkflowTriggerBindingTypePageQuery query, CancellationToken cancellationToken = default) =>
        inner.ListByStimulusTypeAsync(query, cancellationToken);
}
