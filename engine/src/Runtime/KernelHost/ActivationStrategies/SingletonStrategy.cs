using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.KernelHost.ActivationStrategies;

internal sealed class SingletonStrategy : IWorkflowActivationStrategy
{
    public string Alias => ActivationStrategyBuiltIns.Singleton;
    public string DisplayName => "Singleton";
    public string Description => "Only one run of this workflow can be active at a time.";
    public bool RequiresCorrelationId => false;
    public string GetExclusiveKey(WorkflowActivationContext context) => context.DefinitionId;
}
