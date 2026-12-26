# Elsa.Activities.Do

Post-test conditional-loop `Do`/`DoWhile` composite activity module. The activity schedules its single
`Body` branch (through the `Do.Body` named child slot) **before**
any condition check, then re-evaluates the boolean `Condition` input **after** every body completion,
scheduling the body again while it holds. Because the first pass runs unconditionally, the body runs **at
least once** even when the condition is false on entry — this is the post-test counterpart to
[`While`](../While/README.md), which checks the condition first and may run the body zero times. The
composite completes with a `Done` outcome once the condition no longer holds.

A body that completes with a `Break` outcome ends the loop early with `Done` without re-checking the
condition. `Break` is recognized by outcome name so the loop takes no hard dependency on a Break activity
module.

Each pass has its own iteration id, so every run of the body is recorded separately. `Do` has no current item or
index, so it declares no item variable.

## What the body can change to make the loop terminate

The activity reads `Condition` again after every pass. It sees what the body committed: an output of an activity in the
body, or a variable the body set, on the workflow or on a container. A condition over anything else never changes and the
loop does not end.

An unbound or null `Condition` resolves to `false` (the default of `bool`): a `Do` with no condition
wired up still runs its body once (the unconditional first pass) and then completes, because the
post-completion re-evaluation reads `false`.

The runtime activity class (`Activities/Do.cs`) references only the runtime contract surface. The
design-side `LoopStructureHandler` (`../Loops/`, shared by the four loops) references
`Elsa.Workflows.Design.Core`. The activity module bridges both `.Core` sub-domains;
`Elsa.Workflows.Runtime.*` never references `Elsa.Workflows.Design.*` (Elsa §E2.2).
