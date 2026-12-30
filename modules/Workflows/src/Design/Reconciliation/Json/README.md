# Elsa.Workflows.Design.Reconciliation.Json

Feature `JsonWorkflowReconciliation` — reconciles workflow-definition versions from JSON files on disk
into the design catalog at startup, and (opt-in) publishes them so they are executable when the server
reports ready. This is the file-based / GitOps deployment story (spec 147, issue #1157): mount a folder
of definition files, enable the feature in `shells.json`, start the server — zero API calls.

## What this feature provides

- `JsonWorkflowReconciliationSource : IWorkflowReconciliationSource` (`SourceKind = "Json"`) — contributes
  version envelopes read from JSON files to the workflow reconcile pass.
- `JsonWorkflowCatalogReader` — reads one file into `WorkflowVersionReconciliationModel[]`; every IO/parse
  fault becomes an actionable `InvalidWorkflowCatalogJsonException` naming the path.
- `JsonWorkflowCatalogWriter` (`IJsonWorkflowCatalogWriter`) — writes `WorkflowVersionReconciliationModel`s as the
  top-level array the reader reads, through the same `IPayloadSerializer`, so the format has one owner and
  read(write(x)) = x. The file is indented with `\n` line endings, UTF-8 without a byte order mark, and the same
  models always give the same bytes. This feature does not register it: export tooling, such as the Elsa 3
  migration CLI (spec 1237), registers it. IO faults are not wrapped.
- Because the feature extends the abstract `WorkflowsDesignReconciliationFeature`, enabling it also arms
  the reconcile lifecycle: the reconciler, the `[Order(2)]` startup task (on every node, no lock; #2192), and the
  universal contribution handler.

## Options

Configure the primary source under `"JsonWorkflowReconciliation": { "Options": { … } }`.
Optional `AdditionalSources` entries follow the same rules, each with its own source identity and options.

| Option | Required | Semantics |
|---|---|---|
| `SourceId` | yes | Stable identity recorded as the source of the imported definitions. |
| `FilePath` | exactly one of the three | A single JSON file. |
| `Files` | exactly one of the three | Ordered list of `{ "Order": n, "FilePath": "…" }`, read ascending and concatenated. |
| `FolderPath` | exactly one of the three | Directory scanned for `*.json`: **top level only** (non-recursive — mount layouts like Kubernetes ConfigMap `..data` symlink trees would double-read under recursion), deterministic **ordinal file-name order**. Missing folder fails startup naming the path; an empty scan is logged and contributes nothing. |
| `PublishOnReconcile` | no (default `false`) | After a successful pass, the latest reconciled version of each definition this source owns is published in-process (`PublishWorkflow`) — executable at readiness. Requires the `WorkflowsPublishing` feature in the same shell. Idempotent across restarts: a version whose publication slot already holds an active publication of it is skipped. Publish failures are logged per definition and never fail startup. |

Misconfiguration (no `SourceId`, duplicate JSON source identities, or not exactly one path option per source)
fails shell activation at registration with an error naming the rule.

## shells.json example (mounted-folder deployment)

```jsonc
"JsonWorkflowReconciliation": {
  "Options": {
    "SourceId": "mounted-definitions",
    "FolderPath": "/app/workflow-definitions",
    "PublishOnReconcile": true
  }
}
```

```bash
docker run -v ./defs:/app/workflow-definitions:ro -v ./my-shells.json:/app/shells.json:ro …
```

Wait on **`GET /health/ready`** (200 only after shell activation, which includes reconcile + publish).
`GET /` returns 200 unconditionally and is **not** a deployment gate.

## Independent JSON sources and Git composition

Use `Files` or `FolderPath` for several files belonging to one source. Use `AdditionalSources` when catalogs
need separate ownership identities or publication flags:

```json
"JsonWorkflowReconciliation": {
  "Options": {
    "SourceId": "orders",
    "FilePath": "/app/orders.json"
  },
  "AdditionalSources": [
    {
      "SourceId": "billing",
      "FolderPath": "/app/billing",
      "PublishOnReconcile": true
    }
  ]
}
```

Source identities are case-sensitive and must be distinct within this feature. Each source keeps its own
paths and publication flag. Enabling `WorkflowsDesignGitReconciliation` alongside JSON contributes the Git
source to the same reconcile pass; the shared reconciler and import startup task are registered once.
`ReconcilerOptions` is a shared policy supplied by the first registration. Configure the same policy on
both source features when their registration order should not affect it.
Do not use JSON property order to select the policy: `IConfiguration` enumerates object-shaped `Features`
sections by key, so JSON reconciliation precedes Git in that configuration enumeration even if Git is
written first in the file. A policy configured only on a later source does not replace the shared one;
set matching `ReconcilerOptions` on both source features.

Source IDs record provenance; they do not isolate workflow identities or publication authority. Use
distinct definition IDs across independently managed catalogs. With the default `DuplicateHandling: Skip`,
two sources contributing the same definition ID and version share the stored version: a content mismatch
is logged, and a publishing source can publish content imported by an import-only source. Treat all
catalog writers in a shell as trusted to contribute executable workflows. `DuplicateHandling: Throw`
fails reconciliation on duplicates, including unchanged versions on restart.

## Authoring definition files

A file is a top-level JSON array of version envelopes (camelCase):

```jsonc
[
  {
    "definitionId": "wfdef_orders-intake",   // PIN THIS — omitted ids are regenerated per restart → duplicates (the source logs a warning)
    "name": "orders-intake",
    "description": "Intake pipeline",
    "version": "1.0.0",                       // SemVer 2.0.0, author-controlled
    "state": { "rootActivity": { "activityVersionId": "Elsa.WriteLine@4.0.0" /* … */ }, "variables": [], "inputs": [], "outputs": [] },
    "sourceCreatedAt": "2026-08-06T00:00:00Z",
    "deleted": false
  }
]
```

Rules that keep deployments deterministic:

1. **Pin `definitionId`.**
2. **`activityVersionId` names the activity and its version**, as `{activity type}@{version}` without build metadata:
   `Elsa.WriteLine@4.0.0`, in at most 128 characters. A built-in activity without its own version has the version of
   its package. The host runs its installed version when that has the same major version and is the same or later,
   and stores that version (ADR 0101 section 1): a file made for 4.0.0 or 4.0.0-preview.5 runs on 4.0.1. When the
   host is older or has only another major, it logs a warning with the activity, the version the file needs and the
   installed ones, and refuses the workflow. A reusable activity must have exactly the version the file names; its
   author chose that version. During a rolling upgrade or after a rollback, an older host also runs a workflow whose
   activities a newer host already moved to its own versions, unless it uses something the older activity lacks.
3. **Versions are immutable.** Same `(definitionId, version)` with different `state` = broken source; the
   reconciler keeps the stored version and logs the mismatch. Ship a new SemVer instead.
4. **Restarts are no-ops** for unchanged files (`(definitionId, SemVer sort key)` existence check; with
   `PublishOnReconcile`, the publication-slot pre-check).
5. **`"deleted": true`** soft-deletes a *source-owned* definition (never a Studio-authored one); deleted
   definitions are never published, and one that was published is unpublished. Runs in progress finish.
   If unpublishing fails, the error is logged, the workflow stays in service and the next shell start tries again.

## Constitutional basis

- Reconciliation policy: Model X (§E2.8 / §E2.9.5) — creation-time reconcile, no per-pass mutating fields.
- Publish-on-reconcile seam: the publish step is a Publishing-engine subscriber on
  `WorkflowVersionsReconciled` (§2.6.1 independent subscription; Sequential per §2.6.6) — see the
  [reconciliation extension-point catalog](../Elsa.Workflows.Design.Reconciliation/EXTENSION_POINTS.md) and the
  [publishing engine README](../../../Publishing/Elsa.Workflows.Publishing/README.md).
