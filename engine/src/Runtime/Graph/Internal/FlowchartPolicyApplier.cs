using Elsa.Workflows.Runtime.Graph.Exceptions;
using Elsa.Workflows.Runtime.Graph.Models;
using static Elsa.Workflows.Runtime.Graph.Internal.FlowchartScheduler;
using static Elsa.Workflows.Runtime.Graph.Internal.FlowchartScopeResolver;
using static Elsa.Workflows.Runtime.Graph.Internal.FlowchartStateMutator;

namespace Elsa.Workflows.Runtime.Graph.Internal;

/// <summary>
/// Translates a <see cref="FlowchartPolicyDecision"/> into state mutations and scheduling — the
/// <c>FlowchartPathScheduler</c> named in #275. Materializes first-wins race scopes, applies each policy
/// command (schedule node, write diagnostic, complete/wait/cancel path), resolves the target scope and
/// connection for a scheduled node (including loop-iteration scopes on backward edges), and hands off to the
/// join coordinator or the scheduler. Mechanical extraction of the former engine helpers; behavior and
/// ordering are unchanged.
/// </summary>
public sealed class FlowchartPolicyApplier(FlowchartReachabilityAnalyzer reachabilityAnalyzer, FlowchartJoinCoordinator joinCoordinator)
{
    public FlowchartExecutionState ApplyDecision(
        FlowchartRun context,
        FlowchartExecutionState state,
        FlowchartGraph graph,
        FlowchartPolicyDecision decision,
        ExecutionPath currentPath,
        string schedulingActivityExecutionId,
        string policyKind,
        string? defaultScheduleScopeId = null)
    {
        ArgumentNullException.ThrowIfNull(decision);
        var scheduledNodes = new HashSet<string>(StringComparer.Ordinal);
        var selectedRoutes = new FlowchartSelectedRoutes();
        var firstWinsScopeId = ResolveFirstWinsScopeId(state, decision, currentPath, policyKind);
        if (firstWinsScopeId is not null)
        {
            var parentScopeId = defaultScheduleScopeId ?? currentPath.ExecutionScopeId;
            var scope = new ExecutionScope(
                firstWinsScopeId,
                ExecutionScopeKind.Race,
                parentExecutionScopeId: parentScopeId,
                createdByNodeId: currentPath.CurrentNodeId,
                ownerNodeId: currentPath.CurrentNodeId);
            state = AddScope(state, scope);
        }

        foreach (var diagnostic in decision.Diagnostics)
            state = FlowchartDiagnosticAccumulator.Append(state, diagnostic);

        foreach (var command in decision.Commands)
        {
            var effectiveCommand = command;
            if (command.Kind == FlowchartPolicyCommandKind.ScheduleNode)
            {
                if (firstWinsScopeId is not null && string.IsNullOrWhiteSpace(command.TargetExecutionScopeId))
                    effectiveCommand = command with { TargetExecutionScopeId = firstWinsScopeId };
                else if (!string.IsNullOrWhiteSpace(defaultScheduleScopeId) && string.IsNullOrWhiteSpace(command.TargetExecutionScopeId) && string.IsNullOrWhiteSpace(command.ExecutionScopeId))
                    effectiveCommand = command with { TargetExecutionScopeId = defaultScheduleScopeId };
            }
            state = command.Kind switch
            {
                FlowchartPolicyCommandKind.ScheduleNode => ApplyScheduleNodeCommand(context, state, graph, effectiveCommand, currentPath, schedulingActivityExecutionId, policyKind, scheduledNodes, selectedRoutes),
                FlowchartPolicyCommandKind.WriteDiagnostic => ApplyDiagnosticCommand(state, effectiveCommand, currentPath),
                FlowchartPolicyCommandKind.CompleteExecutionPath => UpdatePath(state, currentPath with { Status = ExecutionPathStatus.Completed }),
                FlowchartPolicyCommandKind.WaitExecutionPath => UpdatePath(state, currentPath with { Status = ExecutionPathStatus.Waiting }),
                FlowchartPolicyCommandKind.CancelExecutionPath => UpdatePath(state, currentPath with { Status = ExecutionPathStatus.Canceled }),
                _ => throw NewInvalidPolicyCommand(policyKind, $"Policy command '{effectiveCommand.Kind}' is not supported by this Flowchart execution engine slice.")
            };
        }

        // A policy decides which of its node's outbound connections to take, so the ones it left out are the
        // untaken half of this completion, exactly as an unmatched outcome port is on the routing path. Dead
        // alternatives to a selected target use that target's actual arrival partition. Other dead edges use
        // the decision's default partition.
        //
        // Only when the policy actually routed. A decision that schedules nothing — one that parks the path
        // with WaitExecutionPath, or cancels it — has not answered the routing question at all, and reading its
        // silence as "took none of them" would declare every branch behind that node dead on the strength of a
        // decision the policy has not made yet.
        if (currentPath.CurrentNodeId is not { } sourceNodeId || scheduledNodes.Count == 0)
            return state;

        var deadPathScopeId = firstWinsScopeId ?? defaultScheduleScopeId ?? currentPath.ExecutionScopeId;
        return joinCoordinator.RouteUntakenConnections(
            context,
            state,
            graph,
            sourceNodeId,
            deadPathScopeId,
            ResolveIterationKey(state, deadPathScopeId),
            selectedRoutes,
            schedulingActivityExecutionId);
    }

    private FlowchartExecutionState ApplyScheduleNodeCommand(
        FlowchartRun context,
        FlowchartExecutionState state,
        FlowchartGraph graph,
        FlowchartPolicyCommand command,
        ExecutionPath currentPath,
        string schedulingActivityExecutionId,
        string policyKind,
        HashSet<string> scheduledNodes,
        FlowchartSelectedRoutes selectedRoutes)
    {
        if (string.IsNullOrWhiteSpace(command.NodeId))
            throw NewInvalidPolicyCommand(policyKind, "ScheduleNode command requires a node id.");
        var nodeId = command.NodeId;

        graph.GetRequiredNode(nodeId);
        if (!scheduledNodes.Add(nodeId))
            throw NewInvalidPolicyCommand(policyKind, $"Policy returned duplicate ScheduleNode command for node '{nodeId}'.");

        var executionScopeId = ResolveScheduleTargetScopeId(command, currentPath);
        if (state.Scopes.All(scope => !StringComparer.Ordinal.Equals(scope.ExecutionScopeId, executionScopeId)))
            throw NewInvalidPolicyCommand(policyKind, $"ScheduleNode command references unknown execution scope '{executionScopeId}'.");

        var iterationKey = ResolveIterationKey(state, executionScopeId);
        var connection = ResolveScheduleConnection(graph, command, currentPath, nodeId, policyKind);
        var loopsBack = connection is not null && reachabilityAnalyzer.IsBackwardEdge(graph, connection.Source.NodeId, connection.Target.NodeId);
        if (connection is not null && loopsBack)
        {
            var currentScope = state.Scopes.FirstOrDefault(scope => StringComparer.Ordinal.Equals(scope.ExecutionScopeId, currentPath.ExecutionScopeId))
                ?? throw new InvalidOperationException($"Execution scope '{currentPath.ExecutionScopeId}' not found. ActivityExecutionId='{context.ContainerExecutionId}'.");
            var loopScope = ResolveTargetScope(reachabilityAnalyzer, state, graph, currentScope, connection);
            if (state.Scopes.All(existing => !StringComparer.Ordinal.Equals(existing.ExecutionScopeId, loopScope.ExecutionScopeId)))
                state = AddScope(state, loopScope);
            executionScopeId = loopScope.ExecutionScopeId;
            iterationKey = ResolveIterationKey(state, executionScopeId);
            state = FlowchartDiagnosticAccumulator.Add(state, FlowchartDiagnosticKind.LoopIteration, nodeId, graph.GetConnectionId(connection), currentPath.ExecutionPathId, executionScopeId, $"Flowchart created loop iteration scope '{executionScopeId}' for loopback to '{nodeId}'.");
        }

        if (connection is not null)
        {
            var connectionId = graph.GetConnectionId(connection);
            var arrivalPath = NewPath(state, currentPath.ExecutionPathId, executionScopeId, nodeId, connectionId, schedulingActivityExecutionId, ExecutionPathStatus.Active, iterationKey);
            state = AddPath(state, arrivalPath);
            state = AddArrival(state, arrivalPath, connection, connectionId, schedulingActivityExecutionId);
            selectedRoutes.Record(connection, arrivalPath);

            if (!loopsBack && joinCoordinator.ShouldWaitForTarget(state, graph, nodeId, executionScopeId, iterationKey))
            {
                state = UpdatePath(state, arrivalPath with { Status = ExecutionPathStatus.Waiting });
                return FlowchartDiagnosticAccumulator.Add(state, FlowchartDiagnosticKind.Waiting, nodeId, connectionId, arrivalPath.ExecutionPathId, executionScopeId, $"Flowchart policy '{policyKind}' is waiting at implicit join '{nodeId}'.");
            }

            return joinCoordinator.FireJoinOrContinuation(context, state, graph, nodeId, executionScopeId, iterationKey, schedulingActivityExecutionId, connectionId);
        }

        var scheduledPath = NewPath(state, currentPath.ExecutionPathId, executionScopeId, nodeId, command.ConnectionId, schedulingActivityExecutionId, ExecutionPathStatus.Active, iterationKey);
        state = AddPath(state, scheduledPath);
        state = FlowchartDiagnosticAccumulator.Add(state, FlowchartDiagnosticKind.Scheduled, nodeId, command.ConnectionId, scheduledPath.ExecutionPathId, executionScopeId, $"Flowchart policy '{policyKind}' scheduled node '{nodeId}'.");
        return ScheduleNode(context, state, nodeId, scheduledPath.ExecutionPathId, executionScopeId, scheduledPath.IterationKey, schedulingActivityExecutionId, $"policy:{policyKind}");
    }

    private static string ResolveScheduleTargetScopeId(FlowchartPolicyCommand command, ExecutionPath currentPath)
    {
        if (!string.IsNullOrWhiteSpace(command.TargetExecutionScopeId))
            return command.TargetExecutionScopeId;

        return string.IsNullOrWhiteSpace(command.ExecutionScopeId)
            ? currentPath.ExecutionScopeId
            : command.ExecutionScopeId;
    }

    private static FlowchartConnection? ResolveScheduleConnection(FlowchartGraph graph, FlowchartPolicyCommand command, ExecutionPath currentPath, string nodeId, string policyKind)
    {
        var selected = command.SelectedConnection;
        // A delegated policy can run against a copied context or reuse a command from another graph.
        // A hint can only disambiguate a current outbound edge; public fields remain authoritative.
        if (selected is not null && (currentPath.CurrentNodeId is not { } source ||
                                     selected.Source.NodeId != source || selected.Target.NodeId != nodeId ||
                                     selected.GetId() != command.ConnectionId ||
                                     !graph.GetOutboundConnections(source).Any(edge => ReferenceEquals(edge, selected))))
            selected = null;

        if (selected is not null || !string.IsNullOrWhiteSpace(command.ConnectionId))
        {
            // Built-ins retain the exact selected edge; ID-only custom commands keep their legacy first match.
            var connection = selected ?? graph.FindConnectionById(command.ConnectionId!)
                             ?? throw NewInvalidPolicyCommand(policyKind, $"ScheduleNode command references unknown connection id '{command.ConnectionId}'.");

            if (!StringComparer.Ordinal.Equals(connection.Target.NodeId, nodeId))
                throw NewInvalidPolicyCommand(policyKind, $"ScheduleNode command connection id '{command.ConnectionId}' targets node '{connection.Target.NodeId}' instead of '{nodeId}'.");

            if (currentPath.CurrentNodeId is not null && !StringComparer.Ordinal.Equals(connection.Source.NodeId, currentPath.CurrentNodeId))
                throw NewInvalidPolicyCommand(policyKind, $"ScheduleNode command connection id '{command.ConnectionId}' starts at node '{connection.Source.NodeId}' instead of current node '{currentPath.CurrentNodeId}'.");

            return connection;
        }

        return currentPath.CurrentNodeId is null
            ? null
            : graph.FindConnection(currentPath.CurrentNodeId, nodeId);
    }

    private static FlowchartExecutionState ApplyDiagnosticCommand(FlowchartExecutionState state, FlowchartPolicyCommand command, ExecutionPath currentPath)
    {
        if (string.IsNullOrWhiteSpace(command.Message))
            throw new FlowchartExecutionException("WriteDiagnostic command requires a message.");

        return FlowchartDiagnosticAccumulator.Add(
            state,
            FlowchartDiagnosticKind.PolicyFailure,
            command.NodeId,
            command.ConnectionId,
            command.ExecutionPathId ?? currentPath.ExecutionPathId,
            command.ExecutionScopeId ?? currentPath.ExecutionScopeId,
            command.Message);
    }

    private static FlowchartExecutionException NewInvalidPolicyCommand(string policyKind, string reason) =>
        new($"Flowchart policy '{policyKind}' returned an invalid command. {reason}");

    private static string? ResolveFirstWinsScopeId(FlowchartExecutionState state, FlowchartPolicyDecision decision, ExecutionPath currentPath, string policyKind)
    {
        if (!StringComparer.Ordinal.Equals(policyKind, Internal.Policies.FlowchartPolicyKinds.FirstWins))
            return null;

        if (decision.Commands.All(command => command.Kind != FlowchartPolicyCommandKind.ScheduleNode))
            return null;

        return NewId(state, "scope");
    }
}
