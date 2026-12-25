using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.KernelHost.ActivationStrategies;

/// <summary>Only one run of this workflow can be active at a time.</summary>
internal sealed class SingletonStrategy : IWorkflowActivationStrategy
{
    public string Alias => "Singleton";
    public string DisplayName => "Singleton";
    public bool RequiresCorrelationId => false;
    public string GetExclusiveKey(WorkflowActivationContext context) => context.DefinitionId;
}
