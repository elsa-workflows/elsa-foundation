# Elsa.Activities.Flowchart Extension Points

This module has no contributor interfaces. Gateway behaviour is chosen per node from a fixed set of policy kinds; see the
[README](README.md).

## Activity-owned structure contracts

This module also exposes these activity-owned contracts:

- `Flowchart.Activities` child slot
- `elsa.flowchart.structure` structure payload with schema version `1.0.0`
- `FlowchartStructure.Connections` containing `FlowchartConnection[]`
- `FlowchartStructure.StartNodeId` optional start-node selection
- `FlowchartStructure.NodeMetadata` optional node policy metadata
- `FlowchartStructure.ConnectionMetadata` optional connection policy metadata
- `FlowchartStructure.Variables` optional container-scoped variable declarations (ADR 0027)

## Cross-domain contributions

- `FlowchartStructureHandler` implements `IActivityStructureHandler` (`Elsa.Workflows.Design.Core`) with `SupportsScopedVariables = true` and `ProjectScopedVariables` — a `Flowchart` is a container scope that can own container-scoped variables visible to its descendant activities, using the same generic scope semantics as `Sequence` (ADR 0027). Its `AssessChildResult` states `EarlierProducerRunCanReachConsumer` as whether the producer child can reach itself through connections: each node run is scheduled by the run that completed before it, so on a cycle an earlier pass is behind a later one. For a child with itself that is whether the child is on a cycle. When its analysis cannot be built (a connection to a missing child, a start that is not a child) it states nothing.
- `FlowchartStartEntryProvider` implements `IStructuralStartEntryProvider` (`Elsa.Workflows.Runtime.Core`, spec 238). For the trigger binding preflight's start-path rule, it names where a run started by a trigger enters a Flowchart: the trigger itself when it is a direct child with no inbound connection or is the start node; `null` for a direct child with an inbound connection that is not the start node; otherwise the start node.
- `FlowchartStructureHandler.RelateChildren` (spec 266) orders a node before every node reachable from it (two nodes that reach each other around a cycle are ordered only if one reaches the other within one pass, without going back through a node that dominates it; otherwise they are side-by-side branches of a pass), unless a `merge` join on the way can be reached by an arrival that is neither after nor exclusive with the earlier node; nodes that do not reach each other are unordered (paths leaving different ports included, since any activity may select several outcomes) or, from different trigger entries, mutually exclusive. A join downstream of a `firstWins` race does not order the losing branch either. A node after a `merge` join with overlapping arrivals, or on a branch that a fork on a cycle (any node with several successors, whatever their ports) sends off the cycle, overlaps itself. `CompletesAfterItsChildren` is `false` when a node uses the `firstWins` policy: losing paths are not cancelled at run time.
