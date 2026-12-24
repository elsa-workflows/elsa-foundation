using Elsa.Workflows.Design.Core.Models;

namespace Elsa.Workflows;

/// <summary>A workflow written in C#. Derive from <see cref="WorkflowDefinition{TRequest,TResult}"/>, or from <see cref="WorkflowDefinition{TRequest}"/> when it has no result.</summary>
public interface ICodeFirstWorkflow
{
    /// <summary>The workflow output that holds what the workflow returned.</summary>
    const string ResultOutputName = "result";

    /// <summary>The class of the request the workflow takes.</summary>
    Type RequestType { get; }

    /// <summary>Builds the workflow's authored state.</summary>
    /// <param name="sequenceVersionId">
    /// The catalog id of the installed Sequence activity, which the workflow, its branches and its loop bodies consist of. The host
    /// looks it up, because the package of Sequence has a version of its own.
    /// </param>
    WorkflowDefinitionState Compile(string sequenceVersionId);
}
