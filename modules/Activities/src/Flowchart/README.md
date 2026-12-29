# Elsa.Activities.Flowchart

The Flowchart activity: a composite that runs its children along the connections between them. The class
(`Activities/Flowchart.cs`) owns the checkpoint, the child schedule and the outcome; the routing and join decisions are
the graph engine's (`Elsa.Workflows.Runtime.Graph`).

## Execution

- A run starts with a root execution scope and root execution path.
- Where a run starts (spec 238): when the run's trigger node is a direct child, the Flowchart begins there, so a Flowchart with several start triggers runs only the branch whose trigger fired. Otherwise it begins at its start node: on a direct run, or when the trigger is not one of its own children. The trigger id is workflow-wide, so a nested Flowchart honours it only when the trigger is its own child, and a Flowchart that a loop starts again begins at the trigger on every pass. Loop-closing edges are classified from the start node first, then from the trigger children, so a loop that only a trigger branch reaches is classified from where the run enters it.
- Where a start trigger may sit (spec 238, the start-path rule): as a direct child with no incoming connection, as the start node, or deeper through the start node. Publishing refuses any other placement, because a run starting there would skip the work upstream of it. `FlowchartStartEntryProvider` answers this for the trigger binding preflight.
- A node with several inbound connections waits until every one of them has answered, with a live or a dead arrival, and at least one is live (ADR 0064).
- Loopbacks create loop-iteration scopes, so arrivals from one iteration cannot satisfy joins in another.
- A faulted branch faults the Flowchart, because the join it leads to could never fire (#308).
- A `Break` outcome with a connection is handled there: the connection is followed, as for any other outcome. Without one, it completes the Flowchart with `Break`, which ends the loop around it, and cancels the other running children.

A node's gateway behaviour is `FlowchartStructure.NodeMetadata[nodeId].PolicyKind`: `decision`, `parallelFork`,
`parallelJoin`, `inclusiveFork`, `inclusiveJoin`, `firstWins` or `merge`. Publishing refuses any other kind.
