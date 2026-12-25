using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>Stable provider-neutral detached-dispatch durability assessment.</summary>
public interface IWorkflowDispatchReadinessAssessor
{
    ValueTask<WorkflowDispatchReadinessReport> AssessAsync(CancellationToken cancellationToken = default);
}
