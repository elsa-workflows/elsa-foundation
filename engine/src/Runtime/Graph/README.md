# Elsa.Workflows.Runtime.Graph: the graph engine

The engine behind the Flowchart activity. Token flow: execution paths with iteration keys, arrivals at joins, BPMN's
gateway kinds as policies, dead paths, and the dead-path join as the default (`FlowchartOptions.JoinPolicyKind`),
with the reachability join kept beside it. No runtime or NuGet dependency.

`FlowchartStructure` and the types in it are also what an author saves: their JSON names are part of the workflow file.

One call is a pure step: `(graph, state, one callback) -> (state, schedules, continuation)`. The host builds a
`FlowchartGraph` from the container's children and `FlowchartStructure`, calls `Start`, `OnChildCompleted` or
`OnChildFaulted` with the stored state, and applies the returned `FlowchartStep`:

- `State` is pruned for persistence (#382). The host stores it and passes it back at the next callback.
- `Live` is the state before pruning, for a host's journal and checks.
- `Scheduled` lists the children to run. The host hands each child's path and scope ids back with its completion.
- `Kind` says whether the container continues, completes or faults. A terminal step never schedules children.

`FlowchartOptions.Flaws` switches on four deliberate defects, marked MUTATION where they act, for the simulation's
mutation check. They are off in every real use.

## Joins

Dead-path answers are matched by source, normalized port and target together with the wire connection id, so a target
with two outcome edges from one source waits for both the live and the dead answer and consumes them together (#4367).
A routing wave emits one dead arrival per distinct structural answer, at the decision and at any all-dead successor.
Untaken alternatives to a selected target use that live arrival's scope and iteration; other untaken targets keep the
continuation's.

A loop may lead back into a node that other nodes lead into as well, and loops may nest. A way back begins the next pass
at once; a join waits only for its other connections. The engine refuses a graph in which a join inside or behind a loop
has a branch that does not pass the loop's head, because that branch arrives in another pass.

## Tests

The conformance corpus and join tests run against this engine through `GraphHarness`: probe leaves with a fixed
outcome, children run first in, first out, execution ids from a pool, and the state carried between callbacks. Two
determinism locks (dead-path and reachability) pin the persisted state byte for byte.
[Graph tests](https://github.com/elsa-workflows/elsa-foundation/tree/main/engine/tests/Runtime/Graph/Tests)

Run from the repository root.

```
dotnet test engine/tests/Runtime/Graph/Tests -c Release
```
