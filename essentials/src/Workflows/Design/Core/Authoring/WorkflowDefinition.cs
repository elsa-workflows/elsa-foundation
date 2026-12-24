using Elsa.Workflows.Design.Core.Models;

namespace Elsa.Workflows.Design.Core.Authoring;

/// <summary>
/// A workflow written in C#, which takes a <typeparamref name="TRequest"/> and returns a <typeparamref name="TResult"/>.
/// The class only describes the workflow: <see cref="Build"/> runs when the workflow is published, not when it runs.
/// </summary>
public abstract class WorkflowDefinition<TRequest, TResult> : ICodeFirstWorkflow
{
    protected abstract void Build(IWorkflowBuilder<TRequest, TResult> workflow);

    Type ICodeFirstWorkflow.RequestType => typeof(TRequest);

    /// <inheritdoc />
    public WorkflowDefinitionState Compile()
    {
        var builder = new WorkflowBuilder<TRequest, TResult>();
        Build(builder);
        return builder.BuildState();
    }
}
