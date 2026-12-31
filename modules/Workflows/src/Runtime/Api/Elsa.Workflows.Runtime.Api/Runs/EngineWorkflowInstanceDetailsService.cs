using System.Collections.Frozen;
using System.Text.Json;
using Elsa.Workflows.Runtime.Api.Coalescing;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Requests;
using Elsa.Workflows.Runtime.Api.ValueAccess;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Inspection.Core;
using Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Runtime.Api;

internal sealed class EngineWorkflowInstanceDetailsService(
    EngineRunReader runs,
    IActivityInspectionContextAsync authorization,
    EngineRunManagementAccess management,
    EngineRunInspection inspection,
    EngineActivityTimeline timeline,
    EngineStepNames names,
    WorkflowValueAccessAudit audit) : IWorkflowInstanceDetailsService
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
        var committed = await inspection.ReadAsync(run, fetchesStoredValues: canInspectSensitive, cancellationToken);
        var mode = run.Header.Ephemeral ? PersistenceMode.Ephemeral : committed.Mode;
        var projection = mode is { } knownMode ? RuntimePersistenceModeProjection.For(knownMode) : null;
        var supportsTimeline = EngineActivityTimeline.Supports(run.Header);
        IReadOnlyList<IncidentStateView> incidents = [];
        if (supportsTimeline && !committed.HasNoIncident)
        {
            // The same journal the activity timeline shows, so the two agree. Without it the run is gone.
            if (await timeline.OpenAsync(run, upperRevision: null, activity: null, cancellationToken) is not { } snapshot) return null;
            incidents = await ProjectIncidentsAsync(run, snapshot.Incidents, canInspectSensitive, cancellationToken);
        }

        var view = new WorkflowInstanceDetailsView(
            WorkflowInstanceSummaryView.From(state, canInspectSensitiveValues: canInspectSensitive) with { CanManage = canManage },
            [],
            incidents,
            IPublishedActivityTestRunReader.IsActivitySource(run.Header.TestStart?.SourceKind)
                ? Outputs
                : await ProjectOutputsAsync(run, canInspectSensitive, cancellationToken),
            projection?.PersistenceMode,
            supportsTimeline || projection is null
                ? projection?.InspectionGranularity
                : RuntimePersistenceModeProjection.BoundaryLevelGranularity,
            Permissions: new WorkflowInstancePermissionsView(canManage, canInspectSensitive))
            {
                ActivitiesDeferred = supportsTimeline,
                Variables = ProjectVariables(run, committed.Variables, canInspectSensitive),
                Inputs = ProjectInputs(run, committed.Inputs, canInspectSensitive)
            };
        if (canInspectSensitive) await audit.RunOpenedAsync(state);
        return view;
    }

    // Each incident on the step that raised it, as that step's own read shows it (#6963).
    private async ValueTask<IReadOnlyList<IncidentStateView>> ProjectIncidentsAsync(EngineRunReader.Run run,
        IReadOnlyList<EngineActivityTimeline.StepIncident> incidents, bool canInspectSensitive, CancellationToken cancellationToken)
    {
        // A redacted message names no step.
        var show = canInspectSensitive && incidents.Count > 0 ? await names.ReadAsync(run, cancellationToken) : null;
        return [.. incidents.Select(item => IncidentStateView.From(run.State.WorkflowExecutionId, item.ActivityExecutionId, item.ExecutableNodeId,
            show is null ? item.Incident : item.Incident with { Message = show(item.Incident.Message) }, canInspectSensitive))];
    }

    private const string MemoryOnly = "Memory-only values are not saved.";
    private const string SensitivityUnknown = "The host no longer has everything this workflow uses, so it cannot tell whether the value is sensitive.";

    // Spec 1266: each declared workflow variable, by name, under the reader's rule.
    private static IReadOnlyList<WorkflowValueView>? ProjectVariables(EngineRunReader.Run run,
        IReadOnlyDictionary<string, ValueEnvelope>? variables, bool canInspectSensitive) =>
        variables is null || run.Executable is not { } executable
            ? null
            : executable.WorkflowVariables
                .OrderBy(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(declaration => declaration.Name, StringComparer.Ordinal)
                .Select(declaration => ProjectValue(declaration.VariableKey, declaration.Name, declaration.StorageDriverKey,
                    variables[declaration.VariableKey], canInspectSensitive))
                .ToArray();

    private static IReadOnlyList<WorkflowValueView>? ProjectInputs(EngineRunReader.Run run, IReadOnlyList<KeyValuePair<string, ValueEnvelope>>? inputs, bool canInspectSensitive)
    {
        var declared = run.Executable?.InputContract?.Inputs.ToDictionary(input => input.Name, input => input.StorageDriverKey, StringComparer.Ordinal);
        return inputs?.Select(input => ProjectValue(input.Key, input.Key, declared![input.Key], input.Value, canInspectSensitive)).ToArray();
    }

    private static WorkflowValueView ProjectValue(string key, string name, string? storageDriver, ValueEnvelope value, bool canInspectSensitive) =>
        storageDriver == WellKnownRuntimeDurableValueStorageDrivers.Memory
            ? new(key, name, null, null, true, MemoryOnly)
            : WorkflowValueView.From(key, name, value, canInspectSensitive);

    private async ValueTask<IReadOnlyDictionary<string, WorkflowOutputView>> ProjectOutputsAsync(EngineRunReader.Run run, bool canInspectSensitive,
        CancellationToken cancellationToken)
    {
        if (await runs.ReadTerminalOutputAsync(run, canInspectSensitive, cancellationToken) is not { } output) return Outputs;
        var at = DateTimeOffset.FromUnixTimeMilliseconds(output.CapturedAt);
        var names = JsonSerializer.Deserialize<string[]>(output.Names) ?? [];
        if (!canInspectSensitive) return names.ToDictionary(name => name, _ => WorkflowOutputView.Redacted(at), StringComparer.Ordinal);

        var protection = run.Executable is { } executable ? inspection.ReadProtection(executable) : null;
        using var values = output.Values is { } bytes ? JsonDocument.Parse(bytes) : null;
        var drivers = run.Executable?.OutputStorageDrivers;
        var stored = drivers is null ? null : await inspection.ReadStoredOutputsAsync(run, cancellationToken);
        return names.ToDictionary(name => name, Project, StringComparer.Ordinal);

        WorkflowOutputView Project(string name)
        {
            if (protection?.IsOutputSensitive(name) != false)
                return new(null, true, protection is null ? SensitivityUnknown : WorkflowValueView.Sensitive, at);
            JsonElement value = default;
            if (stored?.TryGetValue(name, out value) == true || values?.RootElement.TryGetProperty(name, out value) == true)
                return new(value.Clone(), false, null, at);
            return new(null, true, drivers?.GetValueOrDefault(name) == WellKnownRuntimeDurableValueStorageDrivers.Memory
                ? MemoryOnly
                : "The retained workflow output is unavailable.", at);
        }
    }
}
