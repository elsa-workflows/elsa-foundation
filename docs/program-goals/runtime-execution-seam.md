# Runtime Execution Seam

Status: parked. The [clean-slate kernel](clean-slate-kernel.md) replaced this goal's objectives
([ADR 0080 D0](../adr/0080-elsa-4-simplification-decisions.md#d0--focus), #4229).

Area: Workflows Runtime architecture.

## Open follow-up

`Elsa.Workflows.Runtime.JavaScript` references `Elsa.Workflows.Design.Core`, the one allow-listed exception to the
Design/Runtime seam ([constitution](../../.specify/memory/constitution.md), MD-2). Remove it when ownership of the
JavaScript function declarations is settled; the guard entry is `DeferredRuntimeDesignReferences` in
`ArchitectureGuardTests`.
