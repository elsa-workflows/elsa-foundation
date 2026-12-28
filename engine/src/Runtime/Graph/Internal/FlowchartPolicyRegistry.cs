using Elsa.Workflows.Runtime.Graph.Contracts;
using Elsa.Workflows.Runtime.Graph.Exceptions;

namespace Elsa.Workflows.Runtime.Graph.Internal;

internal sealed class FlowchartPolicyRegistry : IFlowchartPolicyRegistry
{
    private readonly object _syncRoot = new();
    private readonly Dictionary<string, IFlowchartPolicy> _policies = new(StringComparer.Ordinal);

    public FlowchartPolicyRegistry(IEnumerable<IFlowchartPolicy> policies)
    {
        foreach (var policy in policies)
            Register(policy);
    }

    public IReadOnlyCollection<IFlowchartPolicy> Policies
    {
        get
        {
            lock (_syncRoot)
                return _policies.Values.ToArray();
        }
    }

    public bool TryGet(string policyKind, out IFlowchartPolicy policy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policyKind);

        lock (_syncRoot)
            return _policies.TryGetValue(policyKind.Trim(), out policy!);
    }

    public IFlowchartPolicy GetRequired(string policyKind)
    {
        if (TryGet(policyKind, out var policy))
            return policy;

        throw new FlowchartExecutionException($"Flowchart policy '{policyKind}' is not registered.");
    }

    public void Register(IFlowchartPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentException.ThrowIfNullOrWhiteSpace(policy.PolicyKind);

        var policyKind = policy.PolicyKind.Trim();

        lock (_syncRoot)
        {
            if (_policies.ContainsKey(policyKind))
                throw new FlowchartExecutionException($"Flowchart policy '{policyKind}' is already registered.");

            _policies[policyKind] = policy;
        }
    }
}
