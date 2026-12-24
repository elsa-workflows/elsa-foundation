# Elsa.Activities.ForEach

Looping `ForEach` composite activity module. The activity evaluates a `Collection` input and runs its
single body activity once per item, through a named body child slot (`ForEach.Body`). Each pass exposes
the current item (`currentItem`) and, by default, its zero-based index (`currentIndex`) to the body: a body
input bound to a `Variable` expression `{ referenceKey: "currentItem", declaringScopeId: <ForEach node id> }`
reads the item of its own pass.

`ForEach` keeps the collection and the current position in its committed state and schedules the body once
per item, under its own iteration id. When a pass completes it schedules the next one, and it completes with
`Done` after the last. A null or empty collection (or an empty body) completes with `Done` without
scheduling the body.

The runtime activity class (`Activities/ForEach.cs`) references only the runtime contract surface. The
design-side `LoopStructureHandler` (`../Loops/`, shared by the four loops) references
`Elsa.Workflows.Design.Core`. The activity module bridges both `.Core` sub-domains;
`Elsa.Workflows.Runtime.*` never references `Elsa.Workflows.Design.*` (Elsa §E2.2).
