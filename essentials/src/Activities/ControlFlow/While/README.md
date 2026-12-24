# Elsa.Activities.While

Conditional-loop `While` composite activity module. The activity evaluates a boolean `Condition` input
**before** each pass and, while it holds, schedules its single `Body` branch through the `While.Body`
named child slot. The condition is re-evaluated on entry and
again after every body completion, so the body runs zero or more times. A condition that is false on
entry completes the composite immediately without ever running the body. The composite completes with a
`Done` outcome once the condition no longer holds.

Each pass has its own iteration id, so every run of the body is recorded separately. `While` has no current item or
index, so it declares no item variable.

## What the body can change to make the loop terminate

The activity reads `Condition` again after every pass. It sees what the body committed: an output of an activity in the
body, or a variable the body set, on the workflow or on a container. A condition over anything else never changes and the
loop does not end.

An unbound or null `Condition` resolves to `false` (the default of `bool`), mirroring `If`: a `While`
with no condition wired up never runs its body and completes immediately.

The runtime activity class (`Activities/While.cs`) references only the runtime contract surface. The
design-side `LoopStructureHandler` (`../Loops/`, shared by the four loops) references
`Elsa.Workflows.Design.Core`. The activity module bridges both `.Core` sub-domains;
`Elsa.Workflows.Runtime.*` never references `Elsa.Workflows.Design.*` (Elsa §E2.2).
