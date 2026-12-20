# Elsa.Activities.Parallel Extension Points

This module does not expose replaceable service contracts in v1. Its activity-owned contracts are:

- `Parallel.Branch[{name}]` child slots (one per branch, at most one branch activity each)
- A distinct child activation for each scheduled branch, tagged with the branch node id
- A `Done` composite outcome emitted once the join condition (default: all branches; optional threshold) is met
- A **composite fault** raised once too many branches reach a terminal non-success state for the success
  threshold to be reachable (fault-aware join, #308)

## Consumed runtime extension points

- The registered `CompositeActivity` callbacks schedule the branches and track which ones may still
  contribute to the join. A join that meets the threshold completes once and cancels the remaining
  work. If the join wins synchronously, a later scheduled branch may never start.
- The legacy `IRuntimeActivityChildFaultHandler` remains the publication signal for child-fault handling.
  Its callback reads durable branch states through the activity-execution store.
- `IRuntimeAcceptsRescheduledFaultedChild` keeps the published rescheduling metadata (#3135).
  The registered retry callback preserves the pending branch obligation when the engine replaces its frame.

## Cross-domain contributions

- `ParallelStructureHandler` implements `IActivityStructureHandler` (`Elsa.Workflows.Design.Core`). It
  projects the per-branch slots from the authored structure, compiles the executable structure (the ordered
  branches with their names and branch node ids, plus the optional join threshold), and round-trips both
  through publishing so the runtime forks/joins without re-reading the design document. `Parallel` is not a
  container scope, so it declares no container-scoped variables (`SupportsScopedVariables` defaults to
  `false`). Its `AssessChildResult` keeps availability `Unknown` and states
  `EarlierProducerRunCanReachConsumer = false`: `Parallel` schedules each branch itself, once per run.
- `ParallelStructureHandler.RelateChildren` states branches `Unordered` (spec 266).
  `CompletesAfterItsChildren` remains conservatively `false` when the threshold is below the runnable branch count.
  Those branches can be cancelled by the join before they complete.
