using System.Collections.Frozen;
using System.Text.Json;
using Elsa.Workflows.Runtime.Api.Coalescing;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Requests;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Inspection.Core;
using Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelApi;

internal sealed class KernelWorkflowInstanceDetailsService(
    KernelRunReader runs,
    IActivityInspectionContextAsync authorization,
    KernelRunManagementAccess management,
    KernelRunInspection inspection,
    KernelActivityTimeline timeline,
    KernelStepNames names) : IWorkflowInstanceDetailsService
{
    private static readonly IReadOnlyDictionary<string, WorkflowOutputView> Outputs = FrozenDictionary<string, WorkflowOutputView>.Empty;

    public async Task<WorkflowInstanceDetailsView?> GetAsync(GetWorkflowInstance request, CancellationToken cancellationToken)
    {
        if (await runs.GetAsync(request.WorkflowExecutionId, cancellationToken) is not { } run) return null;
        var state = run.State;
        if (!await authorization.CanInspectStructureAsync(state, cancellationToken)) return null;

        var canInspectSensitive = await authorization.CanInspectSensitiveValuesAsync(state, cancellationToken);
        var canManage = run.IsolatedReads is null && await management.CanManageAsync(
            await management.GetCallerAsync(cancellationToken), state, cancellationToken);
        var committed = await inspection.ReadAsync(run, cancellationToken);
        var mode = run.Header.Ephemeral ? PersistenceMode.Ephemeral : committed.Mode;
        var projection = mode is { } knownMode ? RuntimePersistenceModeProjection.For(knownMode) : null;
        var supportsTimeline = KernelActivityTimeline.Supports(run.Header);
        IReadOnlyList<IncidentStateView> incidents = [];
        if (supportsTimeline && !committed.HasNoIncident)
        {
            // The same journal the activity timeline shows, so the two agree. Without it the run is gone.
            if (await timeline.OpenAsync(run, upperRevision: null, activity: null, cancellationToken) is not { } snapshot) return null;
            incidents = await ProjectIncidentsAsync(run, snapshot.Incidents, canInspectSensitive, cancellationToken);
        }

        return new WorkflowInstanceDetailsView(
            WorkflowInstanceSummaryView.From(state, canInspectSensitiveValues: canInspectSensitive) with { CanManage = canManage },
            [],
            incidents,
            IPublishedActivityTestRunReader.IsActivitySource(run.Header.TestStart?.SourceKind)
                ? Outputs
                : ProjectOutputs(await runs.ReadTerminalOutputAsync(run, canInspectSensitive, cancellationToken), canInspectSensitive),
            projection?.PersistenceMode,
            supportsTimeline || projection is null
                ? projection?.InspectionGranularity
                : RuntimePersistenceModeProjection.BoundaryLevelGranularity,
            Permissions: new WorkflowInstancePermissionsView(canManage, canInspectSensitive))
            {
                ActivitiesDeferred = supportsTimeline,
                Variables = ProjectVariables(run, committed.Variables, canInspectSensitive),
                Inputs = committed.Inputs?.Select(input => WorkflowValueView.From(input.Key, input.Key, input.Value, canInspectSensitive)).ToArray()
            };
    }

    // Each incident on the step that raised it, as that step's own read shows it (#6963).
    private async ValueTask<IReadOnlyList<IncidentStateView>> ProjectIncidentsAsync(KernelRunReader.Run run,
        IReadOnlyList<KernelActivityTimeline.StepIncident> incidents, bool canInspectSensitive, CancellationToken cancellationToken)
    {
        // A redacted message names no step.
        var show = canInspectSensitive && incidents.Count > 0 ? await names.ReadAsync(run, cancellationToken) : null;
        return [.. incidents.Select(item => IncidentStateView.From(run.State.WorkflowExecutionId, item.ActivityExecutionId, item.ExecutableNodeId,
            show is null ? item.Incident : item.Incident with { Message = show(item.Incident.Message) }, canInspectSensitive))];
    }

    // Spec 1266: each declared workflow variable, by name, under the reader's rule.
    private static IReadOnlyList<WorkflowValueView>? ProjectVariables(KernelRunReader.Run run, VariableFrameState? frame, bool canInspectSensitive) =>
        frame is null || run.Executable is not { } executable
            ? null
            : executable.WorkflowVariables
                .OrderBy(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(declaration => declaration.Name, StringComparer.Ordinal)
                .Select(declaration => WorkflowValueView.From(declaration.VariableKey, declaration.Name,
                    frame.Values[declaration.VariableKey], canInspectSensitive))
                .ToArray();

    private static IReadOnlyDictionary<string, WorkflowOutputView> ProjectOutputs(ActorTerminalOutput? output, bool canInspectSensitive)
    {
        if (output is null) return Outputs;
        var at = DateTimeOffset.FromUnixTimeMilliseconds(output.CapturedAt);
        if (canInspectSensitive && output.Values is { } bytes)
        {
            using var values = JsonDocument.Parse(bytes);
            return values.RootElement.EnumerateObject().ToDictionary(value => value.Name,
                value => new WorkflowOutputView(value.Value.Clone(), false, null, at) { CaptureMode = nameof(RuntimePayloadCaptureMode.Payload) },
                StringComparer.Ordinal);
        }

        var names = JsonSerializer.Deserialize<string[]>(output.Names) ?? [];
        var placeholder = canInspectSensitive && output.Omitted
            ? new WorkflowOutputView(null, true, "The retained workflow output is unavailable.", at)
            : WorkflowOutputView.Redacted(at);
        return names.ToDictionary(name => name, _ => placeholder, StringComparer.Ordinal);
    }
}
