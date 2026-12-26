# Workflows runtime engine API extension points

The per-project catalog of `Elsa.Workflows.Runtime.Api`. The [README](README.md) describes the available run reads.

## Composition

`WorkflowsRuntimeApiFeature` (`WorkflowsRuntimeApi`) depends on
`WorkflowsEngine` and `ApiCapabilities`. Its post-configuration requires the host's
`EngineRuns` and selects one retained workflow read implementation for each contract.

## Implemented replacement contracts

### `IWorkflowInstanceListService` *(API contract — `Elsa.Workflows.Runtime.Api`; engine implementation here)*
- **Kind:** Replacement (one list serves a shell's runtime API).
- **Implementation:** `EngineWorkflowInstanceListService`, scoped. It reads the host's bound tenant through
  `EngineRuns`, newest first and one bounded page at a time, and applies the caller's authorization to each run.

### `IWorkflowInstanceDetailsService` *(API contract — `Elsa.Workflows.Runtime.Api`; engine implementation here)*
- **Kind:** Replacement (one details service serves a shell's runtime API).
- **Implementation:** `EngineWorkflowInstanceDetailsService`, scoped. It reads the exact run through `EngineRuns`
  and uses the runtime API's authorization and summary view. `EngineRunInspection` (internal) reads the run's
  effective execution mode and current workflow variables from the same committed Native checkpoint (spec 1266).

### `IActivityExecutionBrowseSource` and `IActivityExecutionInspectionService` *(API contracts)*

- **Kind:** Replacement (each operation has one serving implementation per shell).
- **Implementations:** `EngineActivityExecutionBrowseSource` and `EngineActivityExecutionInspectionService`, scoped.
  They supply the exact run and its Full journal timeline to the normal runtime API browse and point routes.

### `IPublishedActivityTestRunReader` *(Runtime Core contract)*

- **Kind:** Replacement (one committed-result reader serves the shell).
- **Signature:** [`ReadAsync`](../../../../../../../engine/src/Runtime/Core/Contracts/IPublishedActivityTestRunReader.cs) takes the bound Test Run scope and the
  exact activity source: a published version, or a draft with the candidate version compiled from its saved revision.
- **Implementation:** `EnginePublishedActivityTestRunReader`, scoped. It reads the exact bound activity Test Run and its
  terminal result through the existing engine evidence reader, applying the Runtime inspection policy.
- **Consumer:** Publishing's activity Test Run receipt projection. Replace the reader when the shell uses a different
  provider for committed Test Run evidence.

## Host-composed state consumed

- `EngineRuns` (`Elsa.Workflows.Engine.Serving`): the foundation's reads and the tenant the host binds them to.
