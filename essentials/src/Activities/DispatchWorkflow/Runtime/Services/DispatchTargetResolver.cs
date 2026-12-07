using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Activities.DispatchWorkflow.Runtime.Services;

/// <summary>Why a workflow definition cannot be the target of a dispatch (spec 1255 FR-004, FR-008).</summary>
internal enum DispatchTargetRefusal
{
    /// <summary>No live Published executable of the definition in the tenant.</summary>
    NotPublished,

    /// <summary>More than one live Published executable of the definition in the tenant.</summary>
    Ambiguous,

    /// <summary>The published reference names an executable the store does not hold.</summary>
    MissingExecutable,

    /// <summary>The stored executable's identity differs from the one its reference names.</summary>
    InconsistentExecutable,

    /// <summary>The executable carries no current input contract; its workflow must be published again.</summary>
    RepublishNeeded
}

/// <summary>The executable a dispatch may start and the publication it comes from, or the reason there is none.</summary>
internal sealed record DispatchTargetResolution(
    WorkflowExecutable? Executable,
    WorkflowExecutableSourceReference? Source,
    DispatchTargetRefusal? Refusal,
    string? ArtifactId = null);

/// <summary>
/// The check for what a <c>DispatchWorkflow</c> may start (spec 1255 FR-004): among the publications the caller may
/// use, the definition has exactly one live Published executable, and it carries the current input contract.
/// Publication applies it to a literal target, over the publications of the tenant the parent is published in; the
/// activity applies it to a computed target when the step runs, over <see cref="ListCandidatesAsync"/>.
/// </summary>
internal static class DispatchTargetResolver
{
    /// <summary>
    /// The live Published references of <paramref name="definitionId"/> an execution in <paramref name="tenantId"/> may
    /// start: those published in that tenant and those published without a tenant, which is the rule the runtime applies
    /// to a start in a named tenant. A reference of another tenant is never returned.
    /// </summary>
    public static async ValueTask<IReadOnlyList<WorkflowExecutableSourceReference>> ListCandidatesAsync(
        IWorkflowExecutableSourceReferenceStore sourceReferenceStore,
        string? tenantId,
        string definitionId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var references = await sourceReferenceStore.ListAllAsync(
            WorkflowExecutableReferenceScope.Published,
            liveOnly: true,
            now: now,
            cancellationToken);
        return references
            .Where(reference => (reference.TenantId is null || StringComparer.Ordinal.Equals(reference.TenantId, tenantId)) &&
                                StringComparer.Ordinal.Equals(reference.DefinitionId, definitionId))
            .ToArray();
    }

    /// <summary>Applies the check to the live Published references of one definition the caller may use.</summary>
    public static async ValueTask<DispatchTargetResolution> ResolveAsync(
        IReadOnlyCollection<WorkflowExecutableSourceReference>? candidates,
        IWorkflowExecutableStore executableStore,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(executableStore);
        if (candidates is not { Count: > 0 })
            return Refused(DispatchTargetRefusal.NotPublished);

        var artifactIds = candidates
            .Select(candidate => candidate.ArtifactId)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (artifactIds.Length != 1)
            return Refused(DispatchTargetRefusal.Ambiguous);

        var artifactId = artifactIds[0];
        var source = candidates
            .Where(candidate => StringComparer.Ordinal.Equals(candidate.ArtifactId, artifactId))
            .OrderByDescending(candidate => candidate.PublishedAt)
            .ThenBy(candidate => candidate.SourceReferenceId, StringComparer.Ordinal)
            .First();
        var executable = await executableStore.FindAsync(artifactId, cancellationToken);
        if (executable is null)
            return Refused(DispatchTargetRefusal.MissingExecutable, artifactId);
        if (!StringComparer.Ordinal.Equals(executable.Identity.ArtifactId, artifactId))
            return Refused(DispatchTargetRefusal.InconsistentExecutable, artifactId);
        if (executable.InputContract is null ||
            executable.InputContract.Version != WorkflowExecutableInputContract.CurrentVersion)
            return Refused(DispatchTargetRefusal.RepublishNeeded, artifactId);

        return new DispatchTargetResolution(executable, source, null, artifactId);
    }

    private static DispatchTargetResolution Refused(DispatchTargetRefusal refusal, string? artifactId = null) =>
        new(null, null, refusal, artifactId);
}
