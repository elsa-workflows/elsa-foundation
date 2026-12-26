using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.KernelHost.ActivationStrategies;

internal sealed class CorrelatedSingletonStrategy : IWorkflowActivationStrategy
{
    public string Alias => ActivationStrategyBuiltIns.CorrelatedSingleton;
    public string DisplayName => "Correlated singleton";
    public string Description => "Only one run of this workflow can be active at a time for each correlation id.";
    public bool RequiresCorrelationId => true;

    // The length keeps two different pairs from spelling the same key.
    public string GetExclusiveKey(WorkflowActivationContext context) =>
        $"{context.DefinitionId.Length}:{context.DefinitionId}:{context.CorrelationId}";
}
