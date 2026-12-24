using Elsa.Workflows.Runtime.Core.Contracts;

namespace Elsa.Workflows.Runtime.KernelApi;

/// <summary>The names a run's author gave its steps, for the messages of its incidents and warnings (#6959).</summary>
internal sealed class KernelStepNames(IWorkflowExecutableSourceReferenceStore? references = null)
{
    /// <summary>
    /// Shows a stored message with the steps it names as their author named them, or null when the run has no names. It
    /// reads the run's source reference, which holds them, so only a read that has a message to show asks for it.
    /// </summary>
    internal async ValueTask<Func<string, string>?> ReadAsync(KernelRunReader.Run run, CancellationToken cancellationToken)
    {
        if (references is null || run.State.PinnedSource?.SourceReferenceId is not { Length: > 0 } source ||
            await references.FindAsync(source, cancellationToken) is not { ActivityPresentation: { Count: > 0 } presentation } reference ||
            // A run a Test Run started as a child carries its parent's reference, whose names are the parent's steps.
            reference.ArtifactId != run.Header.Workflow)
            return null;
        var names = presentation.Where(step => step is { ExecutableNodeId.Length: > 0 } && !string.IsNullOrWhiteSpace(step.DisplayName) &&
                step.DisplayName != step.ExecutableNodeId)
            .GroupBy(step => step.ExecutableNodeId, StringComparer.Ordinal)
            .ToDictionary(step => step.Key, step => step.First().DisplayName!, StringComparer.Ordinal);
        if (names.Count == 0) return null;
        // Every step's id, also one without a name, so an id is read whole before its name is looked up (#6980).
        var steps = presentation.Select(step => step?.ExecutableNodeId).Concat(run.Executable?.NodesById.Keys ?? []).Where(id => !string.IsNullOrEmpty(id))
            .Distinct(StringComparer.Ordinal).ToArray();
        return message => IncidentStepNames.Show(message, names, steps!);
    }
}
