using System.Text.Json;
using CShells.Lifecycle;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Authoring;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;
using Kernel.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Hosting;

internal sealed class WorkflowRunner(IShellRegistry shells) : IWorkflowRunner
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan LongestPause = TimeSpan.FromMilliseconds(250);

    public async Task<WorkflowRunResult<TResult>> RunAsync<TWorkflow, TRequest, TResult>(TRequest request, CancellationToken cancellationToken = default)
        where TWorkflow : WorkflowDefinition<TRequest, TResult>
    {
        ArgumentNullException.ThrowIfNull(request);
        var shell = await shells.GetOrActivateAsync(EmbeddedShell.Name, cancellationToken);
        await using var scope = await shell.ServiceProvider.GetRequiredService<IServiceScopeFactory>()
            .CreateAsyncScopeAsync(new PersistenceScope(PersistenceScope.DefaultValue));
        var services = scope.ServiceProvider;

        var run = new ActorRef(await StartAsync(services, typeof(TWorkflow), WorkflowRequestInputs.Read(request), cancellationToken));
        return await WaitAsync<TResult>(services.GetRequiredService<KernelRuns>(), run, cancellationToken);
    }

    private static async Task<string> StartAsync(IServiceProvider services, Type workflow, IReadOnlyDictionary<string, object?> inputs, CancellationToken cancellationToken)
    {
        if (!services.GetRequiredService<EmbeddedWorkflows>().WorkflowTypes.Contains(workflow))
            throw new InvalidOperationException($"Workflow '{workflow}' is not added to this app. Call AddWorkflow<{workflow.Name}>() in AddElsa.");

        var slot = await services.GetRequiredService<IWorkflowActivationAuthority>()
            .FindAsync(EmbeddedWorkflows.DefinitionId(workflow), EmbeddedWorkflows.SlotName, cancellationToken);
        var published = slot?.ActiveActivationId is { } activation
            ? await services.GetRequiredService<IWorkflowExecutableSourceReferenceReader>()
                .FindAsync(WorkflowActivationReferenceIdentity.Create(activation), cancellationToken)
            : null;
        if (published is null)
            throw new InvalidOperationException($"Workflow '{workflow}' is not published.");

        var start = await services.GetRequiredService<IWorkflowStartDispatcher>().DispatchAsync(new(
            published.ArtifactId,
            requestedBy: nameof(IWorkflowRunner),
            inputs: inputs,
            runKind: WorkflowRunKind.PublishedRun,
            sourceSelection: new(published.SourceReferenceId),
            provenanceRequirement: WorkflowExecutableProvenanceRequirement.RequireLiveReference), cancellationToken: cancellationToken);
        return start.CommandDispatch.Status == WorkflowExecutionCommandDispatchStatus.Accepted
            ? start.WorkflowExecutionId
            : throw new InvalidOperationException($"Workflow '{workflow}' was not started: {start.CommandDispatch.Reason}.");
    }

    private static async Task<WorkflowRunResult<TResult>> WaitAsync<TResult>(KernelRuns runs, ActorRef run, CancellationToken cancellationToken)
    {
        for (var pause = FirstCheck; ; pause = pause * 2 < LongestPause ? pause * 2 : LongestPause)
        {
            if ((await runs.GetAsync(run, cancellationToken)).Run?.View.Header is { EndedAt: { } endedAt } ended)
                return ended.Status switch
                {
                    ActorStatus.Finished => new(run.Id, WorkflowRunStatus.Completed, await ReadResultAsync<TResult>(runs, run, endedAt, cancellationToken), null),
                    ActorStatus.Cancelled => new(run.Id, WorkflowRunStatus.Cancelled, default, null),
                    _ => new(run.Id, WorkflowRunStatus.Faulted, default, ended.Fault ?? await runs.ReadFaultAsync(run, cancellationToken))
                };
            if (await runs.IsWaitingAsync(run, cancellationToken))
                return new(run.Id, WorkflowRunStatus.Suspended, default, null);
            await Task.Delay(pause, cancellationToken);
        }
    }

    private static async Task<TResult?> ReadResultAsync<TResult>(KernelRuns runs, ActorRef run, long endedAt, CancellationToken cancellationToken)
    {
        if ((await runs.ReadTerminalOutputAsync(run, endedAt, includeValues: true, cancellationToken))?.Values is not { } values)
            return default;
        using var outputs = JsonDocument.Parse(values);
        return outputs.RootElement.TryGetProperty(ICodeFirstWorkflow.ResultOutputName, out var result)
            ? result.Deserialize<TResult>(JsonBaseline.Options)
            : default;
    }
}
