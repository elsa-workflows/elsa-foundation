# Elsa.Activities.ParallelForEach Extension Points

This module exposes no replaceable service contracts. Its activity-owned contracts are:

- `ParallelForEach.Body` child slot (at most one body activity, run once per collection item)
- A `Done` composite outcome
- Two variables per pass, declared by the ParallelForEach node: the current item (`currentItem`) and, by default, the
  zero-based index (`currentIndex`)

## Cross-domain contributions

- `LoopStructureHandler` (`../Loops/`, registered once per loop activity) implements `IActivityStructureHandler`, as
  [ForEach](../ForEach/EXTENSION_POINTS.md) describes. It differs in `RelateChildren`: passes of this loop overlap, so the
  body is unordered with itself, and the loop completes after its body (spec 266).
