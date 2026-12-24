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
    KernelRunInspection inspection) : IWorkflowInstanceDetailsService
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
        var (effectiveMode, variables) = await inspection.ReadAsync(run, cancellationToken);
        var mode = run.Header.Ephemeral ? PersistenceMode.Ephemeral : effectiveMode;
        var projection = mode is { } knownMode ? RuntimePersistenceModeProjection.For(knownMode) : null;
        var supportsTimeline = KernelActivityTimeline.Supports(run.Header);
        return new WorkflowInstanceDetailsView(
            WorkflowInstanceSummaryView.From(state, canInspectSensitiveValues: canInspectSensitive) with { CanManage = canManage },
            [],
            [],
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
                Variables = ProjectVariables(run, variables, canInspectSensitive)
            };
    }

    // Spec 1266: each declared workflow variable, by name, under the reader's rule.
    private static IReadOnlyList<WorkflowVariableView>? ProjectVariables(KernelRunReader.Run run, VariableFrameState? frame, bool canInspectSensitive) =>
        frame is null || run.Executable is not { } executable
            ? null
            : executable.WorkflowVariables
                .OrderBy(declaration => declaration.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(declaration => declaration.Name, StringComparer.Ordinal)
                .Select(declaration => WorkflowVariableView.From(declaration.VariableKey, declaration.Name,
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
