using Elsa.Workflows.Design.Core.Models;

namespace Elsa.Workflows;

/// <summary>
/// A workflow written in C#, which takes a <typeparamref name="TRequest"/> and returns a <typeparamref name="TResult"/>.
/// The class only describes the workflow: <see cref="Build"/> runs when the workflow is published, not when it runs.
/// </summary>
public abstract class WorkflowDefinition<TRequest, TResult> : ICodeFirstWorkflow
{
    protected abstract void Build(IWorkflowBuilder<TRequest, TResult> workflow);

    Type ICodeFirstWorkflow.RequestType => typeof(TRequest);

    WorkflowDefinitionState ICodeFirstWorkflow.Compile(string sequenceVersionId)
    {
        var builder = new WorkflowBuilder<TRequest, TResult>(sequenceVersionId);
        Build(builder);
        return builder.BuildState();
    }
}

/// <summary>A workflow written in C#, which takes a <typeparamref name="TRequest"/> and returns nothing.</summary>
public abstract class WorkflowDefinition<TRequest> : ICodeFirstWorkflow
{
    /// <inheritdoc cref="WorkflowDefinition{TRequest,TResult}.Build"/>
    protected abstract void Build(IWorkflowBuilder<TRequest> workflow);

    Type ICodeFirstWorkflow.RequestType => typeof(TRequest);

    WorkflowDefinitionState ICodeFirstWorkflow.Compile(string sequenceVersionId)
    {
        var builder = new WorkflowBuilder<TRequest>(resultType: null, sequenceVersionId);
        Build(builder);
        return builder.BuildState();
    }
}
