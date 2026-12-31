# Updating packages on a running host

**Part of:** [Elsa.Foundation.Host package feeds](../foundation-host-feeds.md).

When a new or updated package arrives on a feed, the host **reconciles** (downloads and loads the desired package set) and then **reloads** its shells so they use it. A shell with the workflow engine on SQLite refuses that reload and needs a [host restart](#what-needs-a-restart). This page explains when that happens on each host, what the reload endpoint answers when a shell refuses, and how to trigger a reconcile on demand.

| | `Elsa.Foundation.Host` | `Elsa.Workbench` |
|---|---|---|
| Reloads shells after a package change | Yes, by default (`Elsa:Shells:ReloadOnPackageChange` defaults to `true`) | No, by default (its `appsettings.json` sets it to `false`); reload by hand |

## What needs a restart

A reload builds the shell again from the settings as they are now, moves the traffic to it, and then stops the old one.
New requests are answered all the time, and workflow runs go on. If the new shell can't start, for example because of a
wrong setting or a file that is not valid JSON, the old one keeps serving and the reload reports the failure.

| Change | How it takes effect |
|---|---|
| A feature or feature setting, edited in `shells.json` | At `POST /_module-management/reload` (`Elsa.Foundation.Host`), or [by itself](#reload-when-the-settings-change) when you turn that on. |
| The same through Studio or `POST /modularity/features/apply` | At once, on the host that answered. When `reloadedShellCount` is `0`, the change is saved but not in effect, and the host log says why. |
| A new or updated package | [After the reconcile](#hot-reload-after-a-package-change) |
| Workflow files of `JsonWorkflowReconciliation` | At a reload |
| A workflow published through Studio or the API | At once, on every host |
| An environment variable | Restart. A running process can't get new ones, and a variable wins over the file, so keep a setting that you want to change in the file. |
| Settings outside `CShells`, such as cluster membership, Data Protection, the management key and package feeds | Restart |
| Another database, also through `ConnectionStrings:Elsa` | Stop all hosts before you change the setting. A reload would move the shell to the new database while the services of the host itself stay on the old one, and hosts on two databases don't see each other's runs. |

**An engine on SQLite needs a restart for every change to its shell**, because a SQLite file has one owner and a reload
runs the old and the new engine side by side for a moment. The Workbench and the SQLite preset of the images use it. There
a reload is refused, and the old shell keeps serving.

Things to know about a reload:

- It reaches one host. In a cluster, give each host the same settings and reload the hosts one by one, or let them [do that themselves](#reload-when-the-settings-change).
- An HTTP caller that waits for the answer of a workflow can get a `503`, because the new shell takes over part of the
  work at once. The same happens when a host joins or leaves a cluster. The run itself goes on.
- The old shell gets 30 seconds to finish its requests. After that, the new shell or another
  host repeats an activity that was still running. Ephemeral runs and other unfinished work in memory can be lost, as when a host
  stops.
- Until the old shell has finished, the host runs two. It can then use up to twice its database connections and run up
  to twice the jobs that `JobsPerHost` allows.
- An activity that never returns stays behind in memory with the old shell until the host restarts. If it blocks a thread,
  the host log reports it as critical.
- An optional settings file that is missing counts as empty. Replace a file in one step instead of deleting it first.
- A role that is removed from the settings stays in the database, and a shell that is removed keeps serving until the host restarts.

## Reload when the settings change

Set `Elsa:Shells:ReloadOnSettingsChange` to `true`, and each host reloads its shells when its settings files change. It is off
by default. Any host with `AddFoundationShellHosting` has it, also the Workbench. The host reads the setting when it starts.

- Every 5 seconds the host reads its settings files itself, because a mounted volume often reports no changes. Once two
  reads are equal, whoever writes them has finished, and the host reloads.
- Hosts of a cluster take turns through the shell's [distributed lock](clustering.md), so the others keep serving. Hosts
  that share no lock may reload at the same time.
- When a file can't be read or a setting is refused, the old shell keeps serving. The host logs why, and tries the
  shells that didn't reload again every minute and when the files change.
- Leave it off for an engine on SQLite, which refuses every reload.
- What you change through Studio is saved in the host's own shell file, so a setting in the mounted file wins over it.
- An environment variable still wins over the files, and [some changes still need a restart](#what-needs-a-restart).

In a container, mount a folder with a `shells.json` at `/app/settings`. `Elsa.Foundation.Host` reads
`settings/shells.json` after its other shell files, so the mounted file only needs the settings that differ. Mount the
folder and not the file: a single mounted file, or a Kubernetes ConfigMap with `subPath`, never changes in a running container.

```yaml
apiVersion: v1
kind: ConfigMap
metadata:
  name: elsa-settings
data:
  shells.json: |
    { "CShells": { "Shells": { "default": { "Features": {
        "WorkflowsRuntimeHosting": { "JobsPerHost": 32 } } } } } }
---
# In the pod template of the deployment
containers:
  - name: elsa
    env:
      - { name: Elsa__Shells__ReloadOnSettingsChange, value: "true" }
    volumeMounts:
      - { name: settings, mountPath: /app/settings, readOnly: true }
volumes:
  - name: settings
    configMap: { name: elsa-settings }
```

Kubernetes brings a changed ConfigMap to each pod after up to about a minute. Keep passwords and connection strings in a
Secret. To see on each host whether the change is in effect, send `GET /_module-management/settings` with the management key:

| Field | Meaning |
| --- | --- |
| `version` | A short hash of what the files set. Hosts with the same files show the same one. `null` when a file can't be read. |
| `inEffect` | Whether every active shell uses that version. |
| `shells` | The version that each active shell uses. `null` when the files changed while it was built. |
| `lastReload` | When the host last reloaded its shells and whether all of them succeeded, or `null`. A reload after a package change doesn't count. |

The metric `elsa.host.settings.pending` reports the same for [monitoring](../monitoring.md). To decide yourself when a host
reloads, leave the setting off and send `POST /_module-management/reload` from your own tooling.

## Hot reload after a package change

`Elsa.Foundation.Host` picks up a newly reconciled package without a restart. `Elsa.Workbench` refreshes its feature
catalog when a package arrives and switches at the next shell reload (below).
Both hosts configure `CShells.Nuplane` with `AddFoundationNuplane()`, and register it with
`WithNuplaneFeatureDiscovery()` after Nuplane's auto-loader. When a reconciliation cycle that added, updated or removed a
package completes — not when packages land on disk, which is before their assemblies are loaded — the integration
refreshes the CShells runtime feature catalog, and reloads the active shells unless
`Elsa:Shells:ReloadOnPackageChange` is `false`. Before any shell is active, it records catalog freshness for
the next shell build and does not schedule an automatic reload. A cycle that changed nothing is skipped, so an edited
shell configuration waits for an explicit reload or a restart. A change the integration could not act on (the refresh
failed, or a shell stayed on its previous generation) is retried after every cycle until it succeeds. A shell with an
engine on SQLite refuses each retry, so the host logs that error after every cycle until it is restarted. The
integration performs no compatibility check of its own: it reloads whatever the cycle applied, which is why the refusal
above has to happen at reconciliation — a refused package is never applied, so there is nothing for the reload to pick
up.

CShells does not throw when a shell's reload fails: it keeps the previous generation active and reports the
failure in that shell's `ReloadResult.Error`. The bridge logs each such shell at `Warning` (an EF module's
refusal) or `Error` (anything else), and `POST /_module-management/reload` answers with a problem document instead
of `200`:

- `409 Conflict` when every shell that stayed on its old generation was refused by an EF module: pending migrations
  under `Migrate:Policy=Validate`, a contracting migration that may not be applied yet, or the schema finalization
  gate. The operator resolves that outside the request and repeats it.
- `500 Internal Server Error` when any failed shell was not such a refusal. Only the exception's type name is
  reported for it; its message stays in the host's log.

When a settings file can't be read, no shell reloads and the answer is a `500` with the title `Configuration not
readable`.

The body is always `application/problem+json`, with the standard `type`, `title`, `status` and `detail`
(one sentence per shell). Unless a settings file couldn't be read, it also has these fields:

| Field | Meaning |
| --- | --- |
| `features` | The number of feature descriptors in the refreshed runtime catalog. |
| `reloaded` | The number of shells that reloaded. |
| `shells` | One entry per shell that stayed on its previous generation, in the order CShells reported them. |

Each entry of `shells`:

| Field | Meaning |
| --- | --- |
| `shell` | The shell's name. |
| `error` | What went wrong. For a refusal, the module's own message; otherwise the exception's type name and a pointer to the host log. |
| `code` | For a refusal, one of the codes below; `null` otherwise. |
| `module` | For a refusal, the EF module; `null` otherwise. |
| `pendingMigrations` | For a refusal, the ids of the migrations it concerns (empty for `schema-activation-refused` and `incompatible-store`); `null` otherwise. |
| `command` | For a refusal, the exact command that resolves it, when there is one; `null` otherwise. |

`code` values:

- `pending-migrations`: the module's database has migrations that are not applied. `command` applies them.
- `contracting-migration-refused`: the pending batch holds a contracting migration that may not be applied yet. `error`
  says which and what it waits for; there is no `command`.
- `schema-activation-refused`: the schema finalization gate refuses to activate the module. `error` names the remedy;
  there is no `command`.
- `incompatible-store`: another version of the module created the database, and its migrations cannot continue from it.
  `error` says what to use instead; there is no `command`.

For `pending-migrations` the command is runnable as it stands, with `--host` the directory of the running host (the one
holding its build output and its `.nuplane` state, not its content root), which is where the tool reads the package set
the host last reconciled:

```
dotnet elsa persistence apply --host "<host directory>" --modules <module> --provider <p> --connection-env ELSA_EF_CONNECTION
```

The host recognises the refusal by `IEfModuleRefusal` (`Elsa.Persistence.Schema`, a shared assembly) and names no EF
type: it carries and shares `Elsa.Persistence.EntityFrameworkCore`, which the module binds, so the tool finds the module
through the host's own copy in the deployed directory. A module whose exception was built against a private copy of `Elsa.Persistence.Schema` too is
recognised by the full name of the interface it implements. Once the command has run, the same `POST` answers `200`
and the shell's generation advances, with no restart.

`Elsa.Workbench` refreshes its feature catalog when a package arrives, and its shells switch at the next shell reload.
It uses the same integration, with automatic reload off. The running shells keep the feature set they were built with until a
shell is reloaded, which composes the refreshed catalog:

- by hand, with `POST /_admin/shells/reload/{name}` or `POST /_admin/shells/reload-all` and the
  `X-Elsa-Module-Management-Key` header;
- by the observer itself, after the cycle, when `Elsa:Shells:ReloadOnPackageChange` is `true`. The Workbench's
  `appsettings.json` sets it to `false`; the option defaults to `true`. Changing the key alone schedules nothing: a package
  that changed while it was `false` reaches the shells at the next package change or explicit reload. A shell whose reload failed keeps its previous generation, and the
  integration logs it as Foundation.Host's does: at `Warning` for an EF module's refusal, with its command and the
  Workbench's directory as `--host`, and at `Error` for anything else.

The `/_elsa/module-management` upload and reconcile endpoints answer `"RequiresReload": true` for the same reason: the
package is reconciled and loaded and the catalog refreshed, but no shell has switched yet. The host-level
`IShellReloader` is `NullShellReloader` (`foundation/Modularity/src/Api/ModuleManagement/ModuleManagementApiServiceCollectionExtensions.cs`, registered by `AddElsaModuleManagement`), a no-op that
reports zero shells reloaded. The one exception is a shell that enables the `ModularityApi` feature: it replaces
`NullShellReloader` inside that shell with a reloader that does reload it, so a feature change applied through that
shell's module API also refreshes the feature catalog and rebuilds that one shell. That is a side effect of applying
feature configuration, not a response to reconciliation.

After an in-place upgrade, the previous release of a package-loaded activity stays loaded. A reloaded shell registers
[the aliases from its selected packages](../../modules/Activities/src/Runtime/Hosting/Tasks/RegisterActivityTypesStartupTask.cs).
The [classic activity versioning guide](https://github.com/elsa-workflows/elsa-foundation/blob/aea76c0b38f18e8037050ea53cef20995ec69a03/essentials/src/Activities/Runtime/Elsa.Activities.Runtime/README.md#activity-versions-after-an-in-place-upgrade) describes how its activator handles workflows pinned
to an earlier activity version.
## Reconciling on demand

`POST /_module-management/reconcile` (with `Elsa:ModuleManagement:Enabled` and the `X-Elsa-Module-Management-Key`
header, like `reload`) runs one reconcile cycle now, the same cycle the folder watcher and the poll interval run, and
answers once it has finished. A wrong or missing key is answered `401`.

Whether a package the cycle added is live in the running shells when the request returns depends on the hot-reload
integration, described in the section [Hot reload after a package change](#hot-reload-after-a-package-change): it reloads active
shells at the end of the cycle only when `Elsa:Shells:ReloadOnPackageChange` is on and a shell is already active. With it
off, an active shell keeps the feature set it was built with until `POST /_module-management/reload` (or a restart). Before
the first activation, the next shell build consumes the pending catalog freshness without an automatic reload. A shell
with an engine on SQLite keeps its feature set until a [restart](#what-needs-a-restart). A shell whose reload was
refused after the cycle is not reported by this request: the host logs it, and `reload` answers it with the `409` or
`500` documented in that same section.

The answer carries Nuplane's `ManualReconcileOutcome`, with its code by name. The status says whether the cycle ran:

| Outcome | Status | Meaning |
| --- | --- | --- |
| `Completed` | `200` | The cycle ran to its end. `runResult.skipped` is `false`. |
| `Accepted` | `200` | Nuplane's code for a cycle still in progress. This request waits for the cycle, so the pinned Nuplane does not produce it here. |
| `Rejected` | `409` | The cycle did not run, because another cycle is already running in this host (`single-flight-active`) or another process owns the store (`store-lock-unavailable`). Repeat the request once that has cleared. |
| `Unavailable` | `503` | The reconcile service failed to run the cycle. `reasonCode` is `reconcile-service-failed`; the failure's message is logged at `Error` with the `correlationId`, never returned, because it can hold paths, feed addresses or connection details. |
| any other code | `500` | A Nuplane newer than this host's reported an outcome code it does not map, so it cannot say whether the cycle ran. `outcomeCode` is the number, `reasonCode` is `reconcile-outcome-unrecognized`, and the host logs it at `Error` with the `correlationId`. |

A `200` is the outcome itself, in camelCase JSON:

```json
{
  "outcomeCode": "Completed",
  "correlationId": "6a1d09e5dc654ded863555321a055673",
  "reasonCode": null,
  "runResult": {
    "skipped": false,
    "changeSet": {
      "added": [ { "id": "Acme.Widgets", "version": "2.0.0", "feedName": "local-packages", "sourceName": "local-packages", "installedAt": "2026-09-30T10:15:59.101+00:00" } ],
      "updated": [],
      "removed": [],
      "correlationId": "6a1d09e5dc654ded863555321a055673",
      "timestamp": "2026-09-30T10:15:59.419047+00:00"
    },
    "failedPackages": [],
    "isDegraded": false,
    "skipReason": 0
  }
}
```

| Field | Meaning |
| --- | --- |
| `outcomeCode` | The outcome's name: `Completed`, `Accepted`, `Rejected` or `Unavailable`; the number for a code this host does not know. |
| `correlationId` | Ties the request to the cycle's log lines. |
| `reasonCode` | For a rejected outcome, `single-flight-active` or `store-lock-unavailable`; for an unavailable one, `reconcile-service-failed`; `null` for the others. |
| `runResult` | The cycle's result. `skipped` is `true` when the cycle did nothing, and `skipReason` says why: `0` not skipped, `1` another cycle was already running in this host, `2` another process owns the store. |
| `runResult.changeSet` | The packages the cycle `added` and `updated` (id, version, feed, source and when it was installed; not where on the host's disk), and the ids it `removed`. An empty feed, or one that changed nothing, has all three empty. Packages acquired as dependencies or by capability selection are listed with the ones asked for; `sourceName` says which. |
| `runResult.failedPackages` / `isDegraded` | The ids of packages that failed to load, and whether the cycle finished degraded. |

A `409`, `503` or `500` is an `application/problem+json` document, as for a refused `reload`, with the standard `type`, `title`,
`status` and `detail` and these fields: `outcomeCode` (`Rejected`, `Unavailable` or the unknown code's number), `reasonCode` (as above) and
`correlationId`.

The request runs through the host's own Nuplane operations, not the ones its shell holds. CShells copies every host
registration into every shell, and a registration made by instance is shared by all of them, but one made by type or by
factory is copied and instantiated again, so a shell has its own instance of Nuplane's trigger queue, and a reconcile
queued on that copy is one no dispatcher reads (#2159). The host takes the operations from its root provider for that
reason, and its composition shares the operations, the coordinator and the trigger ingress with every shell, so a shell
that resolves them gets the host's instance. `HostOwnedServicesAreSharedWithShellsTests` holds that for every Elsa and Nuplane
singleton the host registers: it builds both hosts, activates a shell, and fails on any that the shell holds a second
instance of and that the test does not list with a reason a shell's own copy is right or unreachable. `FoundationHostReconcileTests` pins the answers on the built host, and
`FoundationHostReconcileEndpointTests` the statuses of each outcome.

---

All pages: [Overview](../foundation-host-feeds.md) · [Point the host at a feed](feeds.md) · [Pinning and closures](pinning-and-closures.md) · [Updating packages](updating-packages.md) · [When things fail](failure-modes.md) · [Clustering](clustering.md)
