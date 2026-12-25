using Elsa.Workflows;

namespace Elsa.Hosting;

#pragma warning disable RS0026 // The number of type arguments tells the two methods apart, so the optional token makes no call ambiguous.

/// <summary>Runs workflows written in C#.</summary>
public interface IWorkflowRunner
{
    /// <summary>
    /// Starts a workflow that was added with <see cref="ElsaBuilder.AddWorkflow{TWorkflow}"/>, and returns when it ends or has to wait
    /// for something, such as an event or a timer. A workflow that waits goes on by itself later, also after the app restarted.
    /// When the workflow's activation strategy does not allow a run beside the active one, nothing is started and the status is
    /// <see cref="WorkflowRunStatus.AlreadyRunning"/>.
    /// </summary>
    /// <param name="request">What the workflow works on.</param>
    /// <param name="correlationId">Ties the run to something in your app, such as an order number. Some activation strategies refuse a start without it.</param>
    /// <param name="cancellationToken">Stops the waiting. It does not cancel a run that has started.</param>
    Task<WorkflowRunResult<TResult>> RunAsync<TWorkflow, TRequest, TResult>(TRequest request, string? correlationId = null, CancellationToken cancellationToken = default)
        where TWorkflow : WorkflowDefinition<TRequest, TResult>;

    /// <summary>Starts a workflow that has no result.</summary>
    /// <inheritdoc cref="RunAsync{TWorkflow,TRequest,TResult}"/>
    Task<WorkflowRunResult> RunAsync<TWorkflow, TRequest>(TRequest request, string? correlationId = null, CancellationToken cancellationToken = default)
        where TWorkflow : WorkflowDefinition<TRequest>;
}
