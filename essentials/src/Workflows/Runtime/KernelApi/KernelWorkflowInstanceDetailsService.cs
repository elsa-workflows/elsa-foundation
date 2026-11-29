using System.Collections.Frozen;
using System.Text.Json;
using Elsa.Workflows.Runtime.Api.Coalescing;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Requests;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;
using Elsa.Workflows.Runtime.KernelHost;
using Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelApi;

internal sealed class KernelWorkflowInstanceDetailsService(
    KernelRunReader runs,
    IActivityInspectionContextAsync authorization, KernelRunCompletionSignals? completions = null,
    TimeProvider? timeProvider = null) : IWorkflowInstanceDetailsService
{
    // A kernel turn commits one durable boundary and can execute several activities within it.
    private static readonly TimeSpan ReconciliationInterval = TimeSpan.FromSeconds(2);
    private static readonly RuntimePersistenceModeProjection Balanced = RuntimePersistenceModeProjection.For(PersistenceMode.Balanced);
    private static readonly RuntimePersistenceModeProjection Ephemeral = RuntimePersistenceModeProjection.For(PersistenceMode.Ephemeral);
    private static readonly IReadOnlyDictionary<string, WorkflowOutputView> Outputs = FrozenDictionary<string, WorkflowOutputView>.Empty;

    public async Task<WorkflowInstanceDetailsView?> GetAsync(GetWorkflowInstance request, CancellationToken cancellationToken)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var started = clock.GetTimestamp();
        var budget = TimeSpan.FromSeconds(Math.Clamp(request.WaitForCompletionSeconds, 0, 15));
        var tenant = budget > TimeSpan.Zero ? runs.CompletionTenant : null;
        KernelRunReader.Run? run;
        while (true)
        {
            // Subscribe before reading to cover a commit racing the read. A lost hint gets a slow
            // reconciliation read, and a wake never bypasses the normal authorization or storage checks.
            using var waiter = tenant is null ? null : completions?.Subscribe(tenant, request.WorkflowExecutionId);
            run = await runs.GetAsync(request.WorkflowExecutionId, cancellationToken, probeTerminalOutput: true);
            if (run is not null && !await authorization.CanInspectStructureAsync(run.State, cancellationToken))
                run = null;
            var remaining = budget - clock.GetElapsedTime(started);
            if (waiter is null || remaining <= TimeSpan.Zero ||
                run is { IsolatedReads: not null } ||
                run?.State.Status is WorkflowExecutionStatus.Completed or WorkflowExecutionStatus.Faulted or WorkflowExecutionStatus.Cancelled)
                break;

            var delay = remaining < ReconciliationInterval ? remaining : ReconciliationInterval;
            try { await waiter.Signal.WaitAsync(delay, clock, cancellationToken); }
            catch (TimeoutException) { /* Reconcile with the durable store. */ }
        }
        if (run is null) return null;
        var state = run.State;

        var canInspectSensitive = await authorization.CanInspectSensitiveValuesAsync(state, cancellationToken);
        var mode = run.Header.Ephemeral ? Ephemeral : Balanced;
        return new WorkflowInstanceDetailsView(
            WorkflowInstanceSummaryView.From(state, canInspectSensitiveValues: canInspectSensitive),
            [],
            [],
            ProjectOutputs(await runs.ReadTerminalOutputAsync(run, canInspectSensitive, cancellationToken), canInspectSensitive),
            mode.PersistenceMode,
            mode.InspectionGranularity,
            // Operator routes authorize the selected execution independently.
            Permissions: new WorkflowInstancePermissionsView(CanManage: false, CanInspectValues: canInspectSensitive))
            { ActivitiesDeferred = KernelActivityTimeline.Supports(run.Header) };
    }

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
