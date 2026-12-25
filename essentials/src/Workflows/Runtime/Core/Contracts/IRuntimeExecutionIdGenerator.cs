namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>
/// Generates the identifiers of new runs and of the commands that start them.
/// </summary>
public interface IRuntimeExecutionIdGenerator
{
    string NewWorkflowExecutionId();

    string NewWorkflowExecutionCommandId();
}
