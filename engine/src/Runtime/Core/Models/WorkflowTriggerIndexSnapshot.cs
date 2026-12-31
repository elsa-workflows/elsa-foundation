namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// What a <see cref="Contracts.IWorkflowTriggerIndexObserver"/> is told after what a slot serves changed.
/// </summary>
/// <param name="ArtifactId">The artifact whose activation or deactivation committed.</param>
/// <param name="Bindings">The artifact's trigger bindings, when the coordinator supplies them. The engine's supplies none.</param>
public sealed record WorkflowTriggerIndexSnapshot(
    string ArtifactId,
    IReadOnlyCollection<WorkflowTriggerBinding> Bindings)
{
    /// <summary>Whether what the slot serves changed, so an observer must refresh what it derives from it.</summary>
    public bool RequiresProjectionRefresh { get; init; }

    /// <summary>The logical definition whose slot changed. An artifact can be shared by several definitions.</summary>
    public string? DefinitionId { get; init; }
}
