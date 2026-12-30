using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Requests;
using Elsa.Workflows.Runtime.Api.ValueAccess;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;

namespace Elsa.Workflows.Runtime.Api;

internal sealed class EngineActivityExecutionInspectionService(EngineRunReader runs, EngineActivityTimeline timeline, EngineRecordedValues values,
    IActivityInspectionContextAsync authorization, EngineStepNames names, WorkflowValueAccessAudit audit) : IActivityExecutionInspectionService
{
    public Task<ActivityExecutionInspectionView?> GetAsync(GetActivityExecution request, CancellationToken cancellationToken) =>
        ReadAsync(request, isShown: true, cancellationToken);

    public Task<ActivityExecutionInspectionView?> ConsultAsync(GetActivityExecution request, CancellationToken cancellationToken) =>
        ReadAsync(request, isShown: false, cancellationToken);

    private async Task<ActivityExecutionInspectionView?> ReadAsync(GetActivityExecution request, bool isShown, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ActivityExecutionId);
        if (await runs.GetAsync(request.WorkflowExecutionId, cancellationToken) is not { } run) return null;
        if (!await authorization.CanInspectStructureAsync(run.State, cancellationToken) ||
            await timeline.OpenAsync(run, upperRevision: null, request.ActivityExecutionId, cancellationToken) is not { } snapshot ||
            snapshot.Activities.Find(request.ActivityExecutionId) is not { } activity)
            return null;

        var shown = await NamedAsync(activity, run, cancellationToken) with { ValueSnapshots = await values.ListAsync(run, activity, cancellationToken) };
        var canInspectSensitive = await authorization.CanInspectSensitiveValuesAsync(run.State, cancellationToken);
        var view = ActivityExecutionInspectionView.From(shown,
            canInspectSensitiveValues: canInspectSensitive,
            canResolveValuePayloads: await authorization.CanResolveSensitiveValuePayloadsAsync(run.State, cancellationToken));
        if (isShown && canInspectSensitive) await audit.StepOpenedAsync(run.State, request.ActivityExecutionId);
        return view;
    }

    // The steps an incident's or a warning's message names, by the names their author gave them (#6959).
    private async ValueTask<ActivityExecutionInspectionProjection> NamedAsync(ActivityExecutionInspectionProjection activity,
        EngineRunReader.Run run, CancellationToken cancellationToken)
    {
        if (activity.Incidents.Count == 0 && activity.Warnings is not { Count: > 0 } ||
            await names.ReadAsync(run, cancellationToken) is not { } show)
            return activity;
        return activity with
        {
            Incidents = [.. activity.Incidents.Select(incident => incident with { Message = show(incident.Message) })],
            Warnings = activity.Warnings is { } warnings ? [.. warnings.Select(warning => warning with { Message = show(warning.Message) })] : null
        };
    }
}
