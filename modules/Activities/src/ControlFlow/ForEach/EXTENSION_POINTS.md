# Elsa.Activities.ForEach Extension Points

This module does not expose replaceable service contracts in v1. Its activity-owned contracts are:

- `ForEach.Body` child slot (at most one body activity, run once per collection item)
- A `Done` composite outcome emitted when the collection is exhausted (or empty)
- Two variables per pass, declared by the ForEach node: the current item (`currentItem`) and, by default, the
  zero-based index (`currentIndex`)

## Cross-domain contributions

- `LoopStructureHandler` (`../Loops/`, registered once per loop activity) implements
  `IActivityStructureHandler` (`Elsa.Workflows.Design.Core`). It projects the single body slot from the
  authored structure, compiles the executable structure (the body node id), and round-trips both through
  publishing so the runtime resolves the body without re-reading the design document. `ForEach` is not a container scope, so it declares no container-scoped variables
  (`SupportsScopedVariables` defaults to `false`); its per-iteration item/index are loop-owned and live
  in a per-pass iteration scope, not a container scope. It implements `ProjectIterationVariables` (spec 1222
  FR-004a): `currentItem`, and `currentIndex` unless `ExposeIndex` is the literal `false`, which a script in the body
  reads as variables declared by the ForEach node (`variables.currentItem`), pinned at publish to the loop node. Its `AssessChildResult` keeps availability `Unknown` and states `EarlierProducerRunCanReachConsumer = false`: the loop schedules every pass of its body itself, so an earlier pass is never behind a later one.
- `LoopStructureHandler.RelateChildren` states that passes of the body never overlap, and the loop completes after its body (spec 266).
