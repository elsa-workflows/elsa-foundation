using Elsa.Workflows.Runtime.Graph.Contracts;
using Elsa.Workflows.Runtime.Graph.Internal;
using Elsa.Workflows.Runtime.Graph.Internal.Policies;

namespace Elsa.Workflows.Runtime.Graph;

/// <summary>
/// Wires the engine: the built-in policies, both join semantics, and <see cref="FlowchartOptions"/> choosing between
/// them (dead-path join by default).
/// </summary>
public static class FlowchartEngines
{
    public static IReadOnlyList<IFlowchartPolicy> BuiltInPolicies() =>
    [
        new DirectContinuationFlowchartPolicy(),
        new ImplicitActivationJoinFlowchartPolicy(),
        new DecisionFlowchartPolicy(),
        new ParallelForkFlowchartPolicy(),
        new ParallelJoinFlowchartPolicy(),
        new InclusiveForkFlowchartPolicy(),
        new InclusiveJoinFlowchartPolicy(),
        new FirstWinsFlowchartPolicy(),
        new MergeFlowchartPolicy(),
        new ReachabilityJoinFlowchartPolicy(),
        new DeadPathJoinFlowchartPolicy(),
    ];

    /// <summary>An engine over the built-in policies plus <paramref name="extraPolicies"/>.</summary>
    public static FlowchartExecutionEngine Create(FlowchartOptions? options = null, params IFlowchartPolicy[] extraPolicies)
    {
        var registry = new FlowchartPolicyRegistry([.. BuiltInPolicies(), .. extraPolicies]);
        options ??= new FlowchartOptions();
        var analyzer = new FlowchartReachabilityAnalyzer { Flaws = options.Flaws };
        var joinCoordinator = new FlowchartJoinCoordinator(registry, options);
        return new FlowchartExecutionEngine(analyzer, registry, joinCoordinator, new FlowchartPolicyApplier(analyzer, joinCoordinator), new FlowchartStatePersister());
    }
}
