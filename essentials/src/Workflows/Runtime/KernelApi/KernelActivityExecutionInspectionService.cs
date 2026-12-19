using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Requests;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;

namespace Elsa.Workflows.Runtime.KernelApi;

internal sealed class KernelActivityExecutionInspectionService(KernelRunReader runs, KernelActivityTimeline timeline,
    IActivityInspectionContextAsync authorization, IWorkflowExecutableSourceReferenceStore? references = null) : IActivityExecutionInspectionService
{
    public async Task<ActivityExecutionInspectionView?> GetAsync(GetActivityExecution request, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ActivityExecutionId);
        if (await runs.GetAsync(request.WorkflowExecutionId, cancellationToken) is not { } run) return null;
        if (!await authorization.CanInspectStructureAsync(run.State, cancellationToken) ||
            await timeline.OpenAsync(run, upperRevision: null, request.ActivityExecutionId, cancellationToken) is not { } snapshot ||
            await snapshot.Activities.FindAsync(request.WorkflowExecutionId, request.ActivityExecutionId, cancellationToken) is not { } activity)
            return null;

        return ActivityExecutionInspectionView.From(await NamedAsync(activity, run, cancellationToken),
            canInspectSensitiveValues: await authorization.CanInspectSensitiveValuesAsync(run.State, cancellationToken));
    }

    // The steps an incident's or a warning's message names, by the names their author gave them (#6959). Only a step
    // that has one reads the run's source reference, which holds the names.
    private async ValueTask<ActivityExecutionInspectionProjection> NamedAsync(ActivityExecutionInspectionProjection activity,
        KernelRunReader.Run run, CancellationToken cancellationToken)
    {
        if ((activity.Incidents.Count == 0 && activity.Warnings is not { Count: > 0 }) || references is null ||
            run.State.PinnedSource?.SourceReferenceId is not { Length: > 0 } source ||
            await references.FindAsync(source, cancellationToken) is not { ActivityPresentation: { Count: > 0 } presentation } reference ||
            // A run a Test Run started as a child carries its parent's reference, whose names are the parent's steps.
            reference.ArtifactId != run.Header.Workflow)
            return activity;
        var names = presentation.Where(step => step is { ExecutableNodeId.Length: > 0 } && !string.IsNullOrWhiteSpace(step.DisplayName) &&
                step.DisplayName != step.ExecutableNodeId)
            .GroupBy(step => step.ExecutableNodeId, StringComparer.Ordinal)
            .ToDictionary(step => step.Key, step => step.First().DisplayName!, StringComparer.Ordinal);
        if (names.Count == 0) return activity;
        // Every step's id, also one without a name, so an id is read whole before its name is looked up (#6980).
        var steps = presentation.Select(step => step?.ExecutableNodeId).Concat(run.Executable?.NodesById.Keys ?? []).Where(id => !string.IsNullOrEmpty(id))
            .Distinct(StringComparer.Ordinal).ToArray();
        return activity with
        {
            Incidents = [.. activity.Incidents.Select(incident => incident with { Message = IncidentStepNames.Show(incident.Message, names, steps) })],
            Warnings = activity.Warnings is { } warnings ? [.. warnings.Select(warning => warning with { Message = IncidentStepNames.Show(warning.Message, names, steps) })] : null
        };
    }
}
