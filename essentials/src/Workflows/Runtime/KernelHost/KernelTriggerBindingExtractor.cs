using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Runtime.KernelHost;

/// <summary>
/// Checks recurrence placement at publication preflight. The coordinator derives the durable trigger claims
/// and stages them with the publication slot, so this extractor returns no old-core bindings.
/// </summary>
public sealed class KernelTriggerBindingExtractor(KernelServing? serving = null, IServiceScopeFactory? scopes = null) : IWorkflowTriggerBindingExtractor
{
    public IReadOnlyCollection<WorkflowTriggerBinding> Extract(WorkflowExecutable executable)
    {
        ArgumentNullException.ThrowIfNull(executable);
        if (serving is not null && executable.Nodes.Any(node => serving.OwnsRecurringTrigger(node.ActivityType)))
        {
            using var scope = scopes?.CreateScope();
            serving.ValidateRecurringPlacement(executable, scope?.ServiceProvider.GetService<Elsa.Activities.IActivityRegistry>());
        }
        return [];
    }
}
