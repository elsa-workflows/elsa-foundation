# Elsa.Activities.For

Counted-loop `For` composite activity module. The activity runs a single body once for each index in a
numeric range, advancing by a step each pass, through the `For.Body` named child slot and the runtime
composite-activity seam. Each pass exposes the current index to the body as a per-iteration scoped
variable (`index`, #259 / ADR 0028) and is scheduled with a distinct engine `IterationId` that encodes
the index. When the range is exhausted — or empty — the composite completes with the `Done` outcome.

## How the index reaches the body

The loop owner publishes the per-pass index as a protected `ValueEnvelope` on a typed
`LoopIterationScopeRequest`; scheduling metadata carries identity only. When the body starts,
`RuntimeContainerScopeService` consumes that request and activates a durable `VariableFrameState` — built
by `RuntimeLoopIterationFrameFactory`, exposing the index under the `index` reference key — as the
**innermost** frame on top of the body's enclosing lexical chain (ADR 0028). The body's input
expressions therefore resolve the current index through the **real** expression-evaluation path: a body
input bound to a `Variable` expression `{ referenceKey: "index", declaringScopeId: <For node id> }`
resolves to the current pass's value. This wires #259's loop-frame factory into execution; it is the
shared hook `ForEach`/`While`/`Do` (#264/#266/#267) reuse rather than re-inventing iteration-variable
threading.

## Range / step semantics

- **`Start`** is the first index of a nonempty range. It defaults to `0`.
- **`End`** is the limit and defaults to `0`. The loop excludes it by default.
- **`Step`** is added to the index after each pass. It defaults to `1`. A positive step counts up
  and a negative step counts down.
- Set **`EndInclusive`** to `true` to visit `End` if the index lands exactly on it. This applies
  when counting up or down.

| Start | End | Step | Indices with `EndInclusive = false` | Indices with `EndInclusive = true` |
| --- | --- | --- | --- | --- |
| 0 | 3 | 1 | `0, 1, 2` | `0, 1, 2, 3` |
| 1 | 6 | 2 | `1, 3, 5` | `1, 3, 5` |

> **Porting manually from Elsa 3 (#1117).** For a nonzero step, keep `Start`, `End` and `Step`
> unchanged and set `EndInclusive` to the value the old loop used for `OuterBoundInclusive`.
> The Elsa 3 default is `true`. Elsa 4 defaults to `false`.
>
> Check any `Step` expression that can return zero. With a zero step, Elsa 3 could finish without
> running the body if the range was already empty. Elsa 4 faults before checking the bounds.

To check the range arithmetic in both examples, run
[ForRangeTests](../../../../tests/Activities/ControlFlow/Tests/For/ForRangeTests.cs) from the repository root.

```bash
dotnet test essentials/tests/Activities/ControlFlow/Tests/Elsa.Activities.ControlFlow.Tests.csproj \
  -c Release -p:RestoreLockedMode=true -m:1 \
  --filter 'FullyQualifiedName~Elsa.Activities.For.Tests.ForRangeTests'
```

Boundary rules:

- **Step direction must agree with the range direction.** A step that points away from the end (e.g. a
  positive step with `End < Start`) yields an **empty range**: the body never runs and the loop completes
  immediately. It does not throw and does not loop forever.
- **A wired Step that evaluates to `0` faults the activity** — a zero step can never reach the end, so it
  is a configuration error rather than an empty or infinite loop.
- **An empty range** (`Start == End` with an exclusive end, or a step pointing away from the end) runs
  the body zero times and completes with `Done`.

## Early exit

A body that completes with a `Break` outcome (#261) ends the loop early with `Done`; any other outcome
advances to the next index. `Break` is matched by outcome name so this module takes no hard dependency on
the Break activity module.

## Stateless iteration

The body re-runs as the same executable node with a fresh activity execution per pass. The loop holds no
mutable state across passes: on each child completion it recovers the just-completed index from the
completed child's `IterationId` (surfaced on `ActivityChildCompletedContext.CompletedChildIterationId`)
and computes the next index, so it is safe under the runtime's stateless re-construction of composite
activities.

The runtime activity class (`Activities/For.cs`) references only the runtime contract surface. The
design-side `LoopStructureHandler` (`../Loops/`, shared by the four loops) references
`Elsa.Workflows.Design.Core`. The activity module bridges both `.Core` sub-domains;
`Elsa.Workflows.Runtime.*` never references `Elsa.Workflows.Design.*` (Elsa §E2.2).
