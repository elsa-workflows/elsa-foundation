using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.ActivationStrategies;

/// <summary>The activation strategies this host has, by alias.</summary>
internal sealed class WorkflowActivationStrategies
{
    internal const string CorrelationIdRequiredReason = "CorrelationIdRequired";

    private readonly Dictionary<string, IWorkflowActivationStrategy> _strategies = new(StringComparer.Ordinal);

    public WorkflowActivationStrategies(IEnumerable<IWorkflowActivationStrategy> strategies)
    {
        foreach (var strategy in strategies)
            if (!_strategies.TryAdd(strategy.Alias, strategy))
                throw new InvalidOperationException($"The activation strategies '{_strategies[strategy.Alias].GetType()}' and " +
                    $"'{strategy.GetType()}' have the same alias, '{strategy.Alias}'. Register one of them, or give one another alias.");
    }

    public IReadOnlyCollection<string> Aliases => _strategies.Keys;

    public IWorkflowActivationStrategy? Find(string alias) => _strategies.GetValueOrDefault(alias);

    /// <summary>The key that a run of this workflow has to hold while it is active, or null when the workflow has no strategy.</summary>
    /// <exception cref="WorkflowExecutableStartRejectedException">The strategy needs a correlation id and the start has none.</exception>
    /// <exception cref="NotSupportedException">This host does not have the strategy.</exception>
    public string? GetExclusiveKey(Workflow workflow, string? correlationId)
    {
        if (workflow.ActivationStrategy is not { } alias) return null;
        var strategy = Find(alias) ?? throw new NotSupportedException(
            $"Workflow '{workflow.Definition}' uses activation strategy '{alias}', which this host does not have.");
        if (strategy.RequiresCorrelationId && correlationId is null)
            throw new WorkflowExecutableStartRejectedException(WorkflowExecutableStartRejectionCategory.Input, CorrelationIdRequiredReason,
                $"The workflow uses activation strategy '{strategy.DisplayName}'. Start it with a correlation id.");
        // The length keeps the keys of two strategies apart.
        return $"{alias.Length}:{alias}:{strategy.GetExclusiveKey(new(workflow.Definition, correlationId))}";
    }
}
