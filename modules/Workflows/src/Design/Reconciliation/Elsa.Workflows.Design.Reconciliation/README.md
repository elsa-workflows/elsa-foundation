# Elsa.Workflows.Design.Reconciliation

Reconciliation lifecycle for the workflow definition catalog. Mirrors the activity reconciliation pattern: sources contribute desired workflow versions via `IWorkflowReconciliationSource`; the reconciler diffs against the stored catalog and upserts.

## Invalid items are refused one by one

Before it writes anything for a version the catalog does not hold yet, the reconciler runs its state through
`DraftValidationGate`, the same gate a Studio draft passes at promotion (validators are registered by
`WorkflowDesignValidations`, on which the concrete reconciliation features depend). An item with an error is refused on
its own, like an outdated item: no definition record, no metadata update and no version row is written for it, and its
claim does not reach `WorkflowVersionsReconciled`, so its draft and its published version stay as they were. Correct the
item under the same version and the next start accepts it. Validation warnings do not refuse an item.

The pass logs one warning per error with the definition, the version, the rule and the path (`{node}/inputs/{input}`),
never the message, which can quote authored content. It then goes on: a pass whose only problems are refusals completes
and does not keep the host from becoming ready.

A stored version is not judged again, so its source can still rename or delete the definition after an activity it uses
was uninstalled.

Validation reads what the host holds at that moment. Activities are reconciled earlier in the same start. Connections
are not reconciled from files, so an item that uses a connection is refused until the connection exists and the host
starts again.

## Cross-domain contributions

- **`IStartupTask`** *(Core — `Elsa.Tasks.Core`)* — `WorkflowsVersionReconcilerStartupTask` runs the reconciliation pass at startup on every node, without a lock: its sources are node-local, and concurrent passes converge (#2187, #2189, #2192). Catalog: [`Elsa.Tasks/EXTENSION_POINTS.md`](../../../../../../foundation/Tasks/src/Elsa.Tasks/EXTENSION_POINTS.md)
