# Workflows runtime engine API extension points

The per-project catalog of `Elsa.Workflows.Runtime.Api`. The [README](README.md) describes the available run reads.

## Composition

`WorkflowsRuntimeApiFeature` (`WorkflowsRuntimeApi`) depends on
`WorkflowsEngine` and `ApiCapabilities`. Its post-configuration requires the host's
`EngineRuns`: every run read is served from the engine.

## Related contracts

- To decide per run who may read its structure and values, replace `IActivityInspectionContextAsync`
  ([Inspection Core](../../../../../../../engine/src/Runtime/Inspection/Core/EXTENSION_POINTS.md)).
- To read a run from code, use `IWorkflowRunInspection`
  ([Runtime Core](../../../../../../../engine/src/Runtime/Core/Contracts/IWorkflowRunInspection.cs)).

## Implemented replacement contracts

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
