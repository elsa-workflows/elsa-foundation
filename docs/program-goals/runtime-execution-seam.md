# Runtime Execution Seam

Status: parked. The [clean-slate kernel](clean-slate-kernel.md) replaced this goal's objectives
([ADR 0080 D0](../adr/0080-elsa-4-simplification-decisions.md#d0--focus), #4229).

Area: Workflows Runtime architecture.

## Open follow-up

`Elsa.Workflows.Runtime.JavaScript` no longer references `Elsa.Workflows.Design.Core`, but the allow-list entry for that
exception to the Design/Runtime seam remains. Remove the entry (`DeferredRuntimeDesignReferences` in
`ArchitectureGuardTests`) and the exception in the [constitution](../../.specify/memory/constitution.md) (MD-2).
