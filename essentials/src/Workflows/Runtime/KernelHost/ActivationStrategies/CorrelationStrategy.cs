using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.KernelHost.ActivationStrategies;

/// <summary>Of all workflows that use this strategy, only one run can be active at a time for each correlation id.</summary>
internal sealed class CorrelationStrategy : IWorkflowActivationStrategy
{
    public string Alias => "Correlation";
    public string DisplayName => "Correlation";
    public bool RequiresCorrelationId => true;
    public string GetExclusiveKey(WorkflowActivationContext context) => context.CorrelationId!;
}
