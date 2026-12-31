# Elsa.Activities.For Extension Points

This module does not expose replaceable service contracts in v1. Its activity-owned contracts are:

- `For.Body` child slot (at most one body activity)
- A per-iteration `index` scoped variable (#259 / ADR 0028), exposed to the body each pass
- A `Done` composite outcome when the range is exhausted or empty
- A recognized `Break` body outcome (#261) that ends the loop early, matched by name

## Cross-domain contributions

- `LoopStructureHandler` (`../Loops/`, registered once per loop activity) implements
  `IActivityStructureHandler` (`Elsa.Workflows.Design.Core`). It projects the single body slot from the
  authored structure, compiles the executable structure (the body node id), and round-trips both through
  publishing so the runtime resolves the body without re-reading the design document. `For` is not a container scope, so it declares no container-scoped variables
  (`SupportsScopedVariables` defaults to `false`); `For` schedules each pass of its body with that
  pass's `index`. `ProjectIterationVariables` declares it at design time (spec 1222 FR-004a), so a body script reads `variables.index`, pinned at publish to the For node. Its `AssessChildResult` keeps availability `Unknown` and states `EarlierProducerRunCanReachConsumer = false`: the loop schedules every pass of its body itself, so an earlier pass is never behind a later one.
- `LoopStructureHandler.RelateChildren` states that passes of the body never overlap, and the loop completes after its body (spec 266).
