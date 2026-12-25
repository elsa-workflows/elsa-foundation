# Elsa.Activities.ParallelForEach

Looping `ParallelForEach` composite activity. It evaluates a `Collection` input and runs its single body once per item
(`ParallelForEach.Body`), with several passes in progress at the same time. Each pass reads its own item (`currentItem`)
and, by default, its zero-based index (`currentIndex`), as in [`ForEach`](../ForEach/README.md).

- **Order.** Passes start in item order. They take turns within the run, not on separate threads: a pass that waits (a
  delay, an event, a background step) lets the others go on.
- **Limits.** `MaxDegreeOfParallelism` passes are in progress at most: 16 by default, from 1 to 64. A collection of more
  than 1,000 items faults the loop with `parallelforeach.items.limit` before any pass starts, because the items and every
  open pass are part of one run's state ([why](../../../../../docs/architecture/large-fan-out.md#release-1-a-documented-cap)).
  Split larger work into batches: a `ForEach` over the batches that starts a workflow for each one.
- **Completion.** The loop completes with `Done` when every pass has completed; at once for a null or empty collection
  or an empty body.
- **Break** ends its own pass. The other passes go on, and the remaining items still get theirs.
- **Results.** A step that reads the result of an earlier step in the body gets the result of its own pass.
- **Faults.** The run's incident strategy decides. Under `Fault` the loop faults with the pass and starts no other. The
  passes in progress still run the steps that are due; the run then ends faulted, without waiting for a pass that waits.
  Under `ContinueWithIncidents` every item gets its pass and the loop then ends without an outcome. In a run that asks for
  intervention, the faulted pass keeps its place under the degree and can be retried on its own while the others go on.
- **Shared variables.** Passes run in no fixed order relative to each other, so a body that writes a variable declared
  outside the loop gets the `ValueFlow/ConcurrentWrite` warning at publication. A variable declared inside the body exists
  once per pass.
