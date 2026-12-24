using Elsa.Workflows.Design.Core.Authoring;

namespace Elsa.Hosting;

/// <summary>Runs workflows written in C#.</summary>
public interface IWorkflowRunner
{
    /// <summary>
    /// Starts a workflow that was added with <see cref="ElsaBuilder.AddWorkflow{TWorkflow}"/>, and returns when it ends or has to wait
    /// for something, such as an event or a timer. A workflow that waits goes on by itself later, also after the app restarted.
    /// </summary>
    /// <remarks>Cancelling the token stops the waiting. It does not cancel a run that has started.</remarks>
    Task<WorkflowRunResult<TResult>> RunAsync<TWorkflow, TRequest, TResult>(TRequest request, CancellationToken cancellationToken = default)
        where TWorkflow : WorkflowDefinition<TRequest, TResult>;
}
