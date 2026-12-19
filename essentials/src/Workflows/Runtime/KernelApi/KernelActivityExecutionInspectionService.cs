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

    // The steps an incident's message names, by the names their author gave them (#6959). Only a step with an incident
    // reads the run's source reference, which holds the names.
    private async ValueTask<ActivityExecutionInspectionProjection> NamedAsync(ActivityExecutionInspectionProjection activity,
        KernelRunReader.Run run, CancellationToken cancellationToken)
    {
        if (activity.Incidents.Count == 0 || references is null || run.State.PinnedSource?.SourceReferenceId is not { Length: > 0 } source ||
            (await references.FindAsync(source, cancellationToken))?.ActivityPresentation is not { Count: > 0 } presentation)
            return activity;
        var names = presentation.Where(step => !string.IsNullOrWhiteSpace(step.DisplayName) && step.DisplayName != step.ExecutableNodeId)
            .GroupBy(step => step.ExecutableNodeId, StringComparer.Ordinal)
            .ToDictionary(step => step.Key, step => step.First().DisplayName!, StringComparer.Ordinal);
        return names.Count == 0 ? activity : activity with
        {
            Incidents = [.. activity.Incidents.Select(incident =>
                incident with { Message = IncidentStepNames.Show(incident.Message, activity.ExecutableNodeId, names) })]
        };
    }
}
