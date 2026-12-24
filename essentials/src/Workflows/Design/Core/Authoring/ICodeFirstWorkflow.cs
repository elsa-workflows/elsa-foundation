using Elsa.Workflows.Design.Core.Models;

namespace Elsa.Workflows.Design.Core.Authoring;

/// <summary>A workflow written in C#. Derive from <see cref="WorkflowDefinition{TRequest,TResult}"/>.</summary>
public interface ICodeFirstWorkflow
{
    /// <summary>The workflow output that holds what the workflow returned.</summary>
    const string ResultOutputName = "result";

    /// <summary>The class of the request the workflow takes.</summary>
    Type RequestType { get; }

    /// <summary>Builds the workflow's authored state.</summary>
    WorkflowDefinitionState Compile();
}
