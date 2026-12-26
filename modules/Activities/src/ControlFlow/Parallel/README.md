# Elsa.Activities.Parallel

Fork/join `Parallel` composite activity. It schedules every non-empty branch at once, each from its own child slot
(`Parallel.Branch[{name}]`), and completes with `Done` once the join condition is met: by default when all branches
finish, or when a configured `Threshold` of them did.

The branches make progress independently, not on separate threads: one run executes one step at a time. Each branch is a
node of its own, so their outputs never overwrite each other.

The join is decided from the composite's own state: the branches still pending and how many succeeded or
faulted. A completed branch counts once. When the join completes, the engine cancels the branches that are
still running or scheduled. If a branch runs `Finish`, the engine ends the run and cancels the remaining
branches (#293).

**Fault-aware join (#308).** A faulted branch settles its place in the join. The composite completes with
`Done` once enough branches succeeded to meet the threshold, and **propagates the branch's fault** as soon as
the branches that are left can no longer meet it. With the default (all-branches) threshold a single faulted
branch therefore faults the composite; a lower threshold that the other branches can meet still completes.
The faulted branch keeps its own incident regardless.

The runtime activity class (`Activities/Parallel.cs`) references only the runtime contract surface. The
design-side `ParallelStructureHandler` (`Internal/`) references `Elsa.Workflows.Design.Core`. The activity
module bridges both `.Core` sub-domains; `Elsa.Workflows.Runtime.*` never references
`Elsa.Workflows.Design.*` (Elsa §E2.2).
