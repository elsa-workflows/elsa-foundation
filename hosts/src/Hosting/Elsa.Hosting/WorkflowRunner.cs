using System.Text.Json;
using CShells.Lifecycle;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Serving;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Hosting;

internal sealed class WorkflowRunner(IShellRegistry shells) : IWorkflowRunner
{
    private const int MaxAttempts = 10;
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan LongestPause = TimeSpan.FromMilliseconds(250);

    public Task<WorkflowRunResult<TResult>> RunAsync<TWorkflow, TRequest, TResult>(TRequest request, string? correlationId = null, CancellationToken cancellationToken = default)
        where TWorkflow : WorkflowDefinition<TRequest, TResult> => RunAsync<TRequest, TResult>(typeof(TWorkflow), request, correlationId, cancellationToken);

    public async Task<WorkflowRunResult> RunAsync<TWorkflow, TRequest>(TRequest request, string? correlationId = null, CancellationToken cancellationToken = default)
        where TWorkflow : WorkflowDefinition<TRequest> => await RunAsync<TRequest, object>(typeof(TWorkflow), request, correlationId, cancellationToken);

    private async Task<WorkflowRunResult<TResult>> RunAsync<TRequest, TResult>(Type workflow, TRequest request, string? correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var shell = await shells.GetOrActivateAsync(EmbeddedShell.Name, cancellationToken);
        await using var scope = await shell.ServiceProvider.GetRequiredService<IServiceScopeFactory>()
            .CreateAsyncScopeAsync(new PersistenceScope(PersistenceScope.DefaultValue));
        var services = scope.ServiceProvider;

        var (runId, started) = await StartAsync(services, workflow, WorkflowRequestInputs.Read(request), correlationId, cancellationToken);
        return started
            ? await WaitAsync<TResult>(services.GetRequiredService<EngineRuns>(), new ActorRef(runId), cancellationToken)
            : new() { RunId = runId, Status = WorkflowRunStatus.AlreadyRunning };
    }

    /// <summary>Starts a run, or finds the active run that its activation strategy allows no second one beside.</summary>
    private static async Task<(string RunId, bool Started)> StartAsync(IServiceProvider services, Type workflow,
        IReadOnlyDictionary<string, object?> inputs, string? correlationId, CancellationToken cancellationToken)
    {
        if (!services.GetRequiredService<EmbeddedWorkflows>().WorkflowTypes.Contains(workflow))
            throw new InvalidOperationException($"Workflow '{workflow}' is not added to this app. Call AddWorkflow<{workflow.Name}>() in AddElsa.");

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var start = await DispatchAsync(services, workflow, inputs, correlationId, cancellationToken);
                if (start.CommandDispatch.Status == WorkflowExecutionCommandDispatchStatus.Accepted)
                    return (start.WorkflowExecutionId, true);
                if (start.CommandDispatch.Metadata.TryGetValue(RuntimeMetadataKeys.ActiveRunId, out var activeRunId))
                    return (activeRunId, false);
                if (start.CommandDispatch.Reason != nameof(RefusalReason.TargetMismatch) || attempt == MaxAttempts)
                    throw new InvalidOperationException($"Workflow '{workflow}' was not started: {start.CommandDispatch.Reason}.");
            }
            catch (WorkflowExecutableReferenceRejectedException) when (attempt < MaxAttempts)
            {
                // Same cause as TargetMismatch.
            }

            // Another instance of the app published a new version that this instance has not loaded yet. Nothing was started.
            await LoadPublishedVersionAsync(services, workflow, cancellationToken);
        }
    }

    private static async Task<WorkflowExecutionStartDispatchResult> DispatchAsync(IServiceProvider services, Type workflow,
        IReadOnlyDictionary<string, object?> inputs, string? correlationId, CancellationToken cancellationToken)
    {
        var slot = await services.GetRequiredService<IWorkflowActivationAuthority>()
            .FindAsync(EmbeddedWorkflows.DefinitionId(workflow), EmbeddedWorkflows.SlotName, cancellationToken);
        var published = slot?.ActiveActivationId is { } activation
            ? await services.GetRequiredService<IWorkflowExecutableSourceReferenceReader>()
                .FindAsync(WorkflowActivationReferenceIdentity.Create(activation), cancellationToken)
            : null;
        if (published is null)
            throw new InvalidOperationException($"Workflow '{workflow}' is not published.");

        return await services.GetRequiredService<IWorkflowStartDispatcher>().DispatchAsync(new(
            published.ArtifactId,
            requestedBy: nameof(IWorkflowRunner),
            correlationId: correlationId,
            inputs: inputs,
            runKind: WorkflowRunKind.PublishedRun,
            sourceSelection: new(published.SourceReferenceId),
            provenanceRequirement: WorkflowExecutableProvenanceRequirement.RequireLiveReference), cancellationToken: cancellationToken);
    }

    private static async Task LoadPublishedVersionAsync(IServiceProvider services, Type workflow, CancellationToken cancellationToken)
    {
        var loaded = await services.GetRequiredService<IWorkflowActivationCoordinator>()
            .EnsureServingAsync(EmbeddedWorkflows.DefinitionId(workflow), EmbeddedWorkflows.SlotName, cancellationToken);
        if (loaded.Outcome == WorkflowActivationOutcome.Failed)
            throw new InvalidOperationException($"This instance cannot run the published version of workflow '{workflow}': {loaded.Diagnostic}");
    }

    private static async Task<WorkflowRunResult<TResult>> WaitAsync<TResult>(EngineRuns runs, ActorRef run, CancellationToken cancellationToken)
    {
        for (var pause = FirstCheck; ; pause = pause * 2 < LongestPause ? pause * 2 : LongestPause)
        {
            if ((await runs.GetAsync(run, cancellationToken)).Run?.View.Header is { EndedAt: { } endedAt } ended)
                return ended.Status switch
                {
                    ActorStatus.Finished => new() { RunId = run.Id, Status = WorkflowRunStatus.Completed, Output = await ReadResultAsync<TResult>(runs, run, endedAt, cancellationToken) },
                    ActorStatus.Cancelled => new() { RunId = run.Id, Status = WorkflowRunStatus.Cancelled },
                    _ => new() { RunId = run.Id, Status = WorkflowRunStatus.Faulted, Fault = ended.Fault ?? await runs.ReadFaultAsync(run, cancellationToken) }
                };
            if (await runs.IsWaitingAsync(run, cancellationToken))
                return new() { RunId = run.Id, Status = WorkflowRunStatus.Suspended };
            await Task.Delay(pause, cancellationToken);
        }
    }

    private static async Task<TResult?> ReadResultAsync<TResult>(EngineRuns runs, ActorRef run, long endedAt, CancellationToken cancellationToken)
    {
        if ((await runs.ReadTerminalOutputAsync(run, endedAt, includeValues: true, cancellationToken))?.Values is not { } values)
            return default;
        using var outputs = JsonDocument.Parse(values);
        return outputs.RootElement.TryGetProperty(ICodeFirstWorkflow.ResultOutputName, out var result)
            ? result.Deserialize<TResult>(JsonBaseline.Options)
            : default;
    }
}
