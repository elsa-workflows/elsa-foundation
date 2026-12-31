# dotnet-elsa

The `dotnet elsa` command-line tool: `list`, `plan`, `script`, `script-check`, `apply`, `validate` and `post-migrate`,
and the schema finalization gate's `hold`, `release` and `status` ([spec 181](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/181-schema-finalization-gate/spec.md)).
The `composition` commands init, plan, import, accept, generate, and inspect an authored runtime selection.

Designed by [spec 171](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/171-persistence-script-cli/spec.md) and
[ADR 0076](../../../../docs/adr/0076-persistence-tooling-runs-inside-the-host-closure.md).

## Why there are two projects

`Elsa.Cli` references no EF Core package, no provider engine, and no Elsa persistence assembly, and
neither does `Elsa.Cli.Worker` beside it. A tool that shipped its own EF Core would almost certainly bind a
different EF Core — and a different provider engine — than the host it is scripting for, and would then
produce SQL that host will never run.

So the front end parses the command line and launches the worker inside the **target host's** own
dependency closure:

```
dotnet exec --runtimeconfig <host>.runtimeconfig.json --depsfile <host>.deps.json Elsa.Cli.Worker.dll
```

The worker resolves assemblies exactly as that host's own process would, reaches one frozen entry point
already inside it — `Tooling.EfToolingHost.RunAsync` in the host's `Elsa.Persistence.EntityFrameworkCore` —
reflectively, and exchanges versioned JSON with it over two streams. The request travels over **stdin**, not
in process arguments: arguments are world-readable, which is also why `apply`, `validate` and `post-migrate` take their
connection exclusively via `--connection-env`/`--connection-stdin`
([#1876](https://github.com/elsa-workflows/elsa-foundation/issues/1876)) and never as a flag value. With
`--connection-env NAME` (default `ELSA_EF_CONNECTION`), only the variable's *name* travels to the worker;
the value itself reaches it by ordinary environment inheritance from this process, and the worker reads it
from its own environment. With `--connection-stdin`, this process reads the value from its own stdin — a
stream distinct from the worker's, which is a fresh pipe this process opens for that child — and carries it
inside the request that already travels the worker's stdin.

For a host whose modules arrive as packages, the worker boots that host's own Nuplane loader rather than
resolving assemblies itself. It reads and never writes, unless the operator asks for
[`--restore`](#restoring-a-hosts-package-set---restore): a reconcile pass rewrites the host's state file and
extracts into its install root, which no other command may do to directories it shares with a host.

## Commands

| Command | What it does |
|---|---|
| `persistence list` | Names every EF module the host declares. With no selector, that is every one of them. |
| `persistence plan` | Reports the migrations each selected module would apply, `0 → head`, offline. |
| `persistence script` | Writes flat `NN-<slug>.sql` files plus one `migration-plan.json`. |
| `persistence script-check <dir>` | Regenerates that directory's artifact from its own plan and byte-compares. |
| `persistence apply` | Runs each selected module's compiled migrations against a database, through `EfDatabaseMigrator`/`DbContext.Database.MigrateAsync`. On SQLite it waits for EF's migration lock no longer than the host's `Elsa:Persistence:EntityFramework:Migrate:SqliteMigrationLockStaleAfter` (default 10 minutes), read from its settings files for `--environment`, and fails a lock older than that with the `DELETE` that clears it instead of hanging (a host configured only through its process environment is not visible here). The bound travels in the request, so a host whose persistence build predates that field gets that build's default bound, and the tool prints a one-line warning when it drops a configured one. A module that cannot use the database fails (exit 4) before its migrations run. |
| `persistence validate` | Fails (exit 1) if any selected module has a pending migration against a database (`pending-migrations`), or cannot use the database, such as the workflow engine with a store of another version (`incompatible-store`). Applies nothing. |
| `persistence post-migrate` | Runs selected modules' required post-migration actions against a database. Fails as `validate` does (exit 1) for a module with a pending migration or one that cannot use the database. `hold`, `release` and `status` do too, for each module whose schema family they read. |
| `persistence hold` | Holds a schema family's finalization (`--family`, optionally `--version` and every later one), with a `--reason` and an `--operator` the record's history keeps. Writes the finalization record directly, creating it if no host has yet, so a hold can be placed before any gate-aware host runs, which a canary needs. A hold on a version already finalized is refused (exit 2): the rollback boundary has been crossed. |
| `persistence release` | Releases a hold (`--family`, the same `--version` it was placed with, and `--operator`). The version finalizes at the next evaluation once every counted member reads it. |
| `persistence status` | Prints each selected family's finalized version, the versions this host reads above it and the holds that keep each, any intent in flight, and every hold. `--family` narrows it to one. Under each pending version it names every counted cluster member that cannot read it, as host id and the versions it reads (`waits for: foundation-host-a (reads 1.0.0)`), and after the families it lists the members in the database's `elsa_cluster_members` table: host id, status, whether it is live, last heartbeat and the versions it reads of each family printed. The members are read through the host's own EF closure (the `Cluster.Membership` module), on the same connection, and judged on this machine's clock with the skew allowance the output prints: `--skew-allowance <timespan>`, else the host's `Elsa:Cluster:Membership:SkewAllowance` from its settings files for `--environment`, else 5 s (a host configured through its process environment, or started with `--fast-membership`, needs the flag). A host whose closure carries no membership provider prints `members: this host only`; one whose tooling reports no cluster at all prints `members: cluster membership not reported by this host's tooling`; a database whose membership table is not migrated says why. The pending versions keep their plain line in each case. |

With an explicit configuration context, the selected host owns the source snapshot, resource selection and provider agreement. Offline commands report `targetVerification: not-performed`; live commands match the supplied connection against the selected resource's expected named connection before database access. This does not observe a separately running host.

## Flags

| Flag | Rule |
|---|---|
| `--host <dir>` | Required. The host's published or built output directory. |
| `--packages <dir>` | Repeatable. A package root to resolve modules from; never populated by this tool. |
| `--restore` | Off by default and implied by nothing. Populates *this host's own* package set from its own Nuplane configuration, once, when it records none. Single-point version pins only. Cannot be combined with `--packages` (exit 2). See [Restoring a host's package set](#restoring-a-hosts-package-set---restore). |
| `--provider` | Required for `plan`, `script`, `apply`, `validate` and `post-migrate`, and authoritative: no command substitutes another. |
| `--modules`, `--all`, `--from-host` | Exactly one, for `plan`, `script`, `apply`, `validate` and `post-migrate`. `--from-host` selects every module the host's own enabled shell features declare a dependency on. `list` defaults to every module; `script-check` takes none of them, because the committed plan is what it checks against. |
| `--shell <name>` | The shell whose features are read. With none given, every shell the host configures is read. |
| `--configuration-context <source>` | Opts into host-owned source resolution. Accepts `workbench-json-v1` (Workbench JSON files) or `workbench-json-environment-v1` (those files plus inherited .NET environment values). Requires exactly one `--shell`. |
| `--resource <name>` | Selects one named persistence resource in the explicit context. Requires `--configuration-context`; selected modules must belong to that target. A resource-backed `script` requires this selection. |
| `--schema`, `--output` | `--output` is required for `script`. |
| `--environment <name>` | Which `shells.<name>.json` overlay is read, and what the manifest records. Default `Production` — ASP.NET Core's own default, never this tool's own `ASPNETCORE_ENVIRONMENT`. |
| `--idempotent` | Accepted and implied: every script is idempotent. |
| `--family`, `--version`, `--reason`, `--operator` | `hold`, `release` and `status` only. `--family` and `--operator` are required by `hold` and `release`, `--reason` by `hold`; `status` takes `--family` alone. None of these commands finalizes, forces finalization or lowers a finalized version, and none takes `--configuration-context`. |
| `--connection-env <NAME>` | `apply`/`validate`/`post-migrate`/`hold`/`release`/`status` only. Default `ELSA_EF_CONNECTION`. Reads the connection from this process's own named environment variable. |
| `--connection-stdin` | `apply`/`validate`/`post-migrate`/`hold`/`release`/`status` only. Reads the connection from this process's own stdin instead. |

There is no `--connection` flag (D7): giving one is a usage error, not a silently ignored value.

## Resource-aware runs

The [tooling contract](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/173-shared-persistence/contracts/tooling.md) defines the full
selection, compatibility, and evidence rules. The supported explicit sources are `workbench-json-v1`
(the selected Workbench JSON files) and `workbench-json-environment-v1` (those files plus the
operator-supplied environment inherited by this process). Both require one `--shell`. The second source
does not inspect another running host and cannot claim runtime parity.

When a resource is selected, module scope must fit that resource's declared target group. `--modules`
keeps the exact requested set and refuses a module outside the group; `--all` also refuses if any
discovered module is outside it; `--from-host` selects enabled enrolled candidates associated with the
resource, including their dependencies. The tool never silently filters an explicit selection or adds a
dependency from another target group. Context-only `list` and `plan` can describe
the shell; `script` and live operations involving resource participants require `--resource`. `script-check`
gets its source, resource, shell, and module selection from the committed manifest and accepts no new
selection flags.

Offline `list`, `plan`, `script`, and `script-check` validate configuration and module scope but do not
look up expected connection values. Their `targetVerification: not-performed` evidence is not a live
connection match. For `apply`, `validate`, and `post-migrate`, the worker compares the explicitly supplied
environment/stdin connection with the expected named connection from the selected host context before
constructing a `DbContext` or opening a database. A mismatch refuses; neither connection value, its hash,
raw configuration paths, nor provider/reflection exception details belong in output, manifests, logs, or
process arguments.

On a host with the new tooling API, no-selector execution first checks whether enabled consumers have
resource intent. Applicable intent requires an explicit context; unresolved or malformed intent is not
treated as legacy. A host without a composer can only report legacy-only when no resource-key hint exists;
older or partial APIs refuse resource hints rather than downgrading. A legacy invocation with no resource
intent retains its existing path. These checks do not make arbitrary resource splits ready: the verified
shared-target receipt covers the enabled default-shell Runtime, Workflows Design, Activities Design, and
Publishing module set. It does not establish individual data behavior for every opt-in Runtime feature.
The separate Structured Logs/OpenTelemetry target is described in the [diagnostics EF group](../../../../docs/reference/diagnostics-ef-group.md).

### Setting review file

`--setting-review` names the settings a person has judged. It is strict JSON; a field matches only on the exact feature
ID and pointer, and `portable: true` asserts that the value may be shown and exported. `import` withholds the value of
an unlisted or non-portable setting and refuses a type that differs from the source. An authored setting that is
unlisted, non-portable or differently typed refuses with `bridge-portable-unsafe`. Provider and connection settings are
never portable.

```json
{"schemaVersion":"1","fields":[{"featureId":"…","pointer":"/Path/To/Setting","type":"string","portable":true}]}
```

`type` is `boolean`, `number`, `string`, `null`, `object` or `array`.

### Reloading a running Workbench

`GET /_admin/composition/default-shell/observation` reports the active shell generation; `POST …/reload` reloads it.
Both need the management API key header. A reload answers `ready`, `reload-failed` or `reload-uncertain`.
A shell with the workflow engine on SQLite answers `reload-failed`: it
[needs a restart](../../../../docs/host-feeds/updating-packages.md#what-needs-a-restart).
`candidateMatch` is always `unverified`: neither call proves that your candidate files are what runs. If the POST
response is lost, do not retry blindly; read the observation. A changed `processInstanceId` means a new process, which
startup-bound settings need.

## Inspecting an accepted runtime candidate

Use `composition inspect` after editing and accepting a composition, before generating host files:

```sh
dotnet elsa composition inspect \
  --host ./host-output \
  --host-dir ./host-config \
  --shell default \
  --environment Production \
  --composition ./accepted.json \
  --trust-host-code \
  --format json
```

`--host` is the installed framework-dependent host output containing its assembly, runtimeconfig and
deps file. `--host-dir` is the separate directory containing the source Workbench JSON files. The
composition must have a current accepted exact selection. Supply `--catalog` for an external pinned
catalog and repeat `--workspace-profile` for supplied workspace definitions; acceptance and generation
use these selection inputs too. Supply `--setting-review` when the settings edits require that review;
import and generation also consume setting review, while acceptance has no setting-review option. Each invocation captures its inputs independently; inspection does not pin a later
generation run. Supplied unused profile files are also captured and rechecked. Repeat `--packages` only
for already installed package roots. Inspection does not support `--restore` or acquire packages.

The command freezes the captured source and intent inputs, builds the post-edit candidate in memory
once, and sends it over private stdin to the worker in the selected host closure. The host's independently versioned candidate
capability composes defaults, resolves actual feature dependencies, reconciles the exact accepted set,
and runs the shared EF resource preparer with configured connection-value comparisons enabled. Explicit
removals disable code-only host defaults too. A required disabled feature, extra dependency, unavailable
feature, stale accepted selection or conflicting persistence layout refuses instead of silently changing
the selection. Installed closure metadata is observed and rechecked, with the documented ABA,
pre-Main and unfingerprinted-asset limits; this is not atomic package-integrity proof. Older hosts without
this capability refuse; inspection does not fall back to their live or legacy tooling path.

The output contains `plan` and a separate `configurationResolution`. The latter reports logical resource,
provider and connection-reference choices and the scope of their selectors. Connection values, captured
file bytes and private correlation tokens are omitted. The plan's persistence remains `unchecked`:
inspection does not prove a physical target, connectivity, schema/migration readiness, activation or parity
with a separately running host. Legacy targets remain unprojected. Exact winning-file provenance and
external environment/CLI/custom configuration providers are unverified in this file-only operation.

`--trust-host-code` is required because the declared host composer executes in the child; this is not a
sandbox for arbitrary host code. The Elsa-owned inspection path does not activate a shell, open a
database or run migrations; arbitrary trusted composer code is not constrained by that guarantee.
The Elsa-owned path does not write source files or publish a temporary candidate directory. All captured
inputs are rechecked before a complete preview is written; a changed input refuses without a partial preview.
Native capture retains the checked parent directories until the regular file is acquired and refuses
user-controlled parent links or Windows reparse points. The standard macOS temporary/configuration aliases
remain supported. Input rechecks also run before reporting post-dispatch nonfatal refusals, after owned cleanup.
Exit code 0 is a complete preview, which is not proof of runtime readiness. 2 refuses the request itself (intent,
selection, configuration, trust or cancellation) and 3 reports that the host or its inputs could not be resolved.
Neither prints a preview. The output defaults to text; `--format json` provides the same facts. `--timeout-seconds` defaults to 60
and accepts 1–300. The worker exchange is byte-bounded, stderr is drained and discarded, and owned child
cleanup has a separate finite budget.

A subsequent `composition plan --composition ./accepted.json` still performs file-only planning and
reports persistence as unchecked. Inspecting does not amend the accepted document or attach a readiness
verdict. The complete boundary and proof requirements are in
[spec 187](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/187-effective-persistence-preview/spec.md) and its
[candidate-inspection contract](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/187-effective-persistence-preview/contracts/candidate-inspection-v1.md).

### Supplying intended environment values

For an enrolled Workbench build, add `--environment-input ./private-environment.json` to the inspection
command above. Supply exactly one regular JSON file:

```json
{"version":1,"entries":[{"key":"ConnectionStrings__Elsa","value":"Data Source=example.db"}]}
```

The file supplies intended configuration values; the command does not read or change the process
environment. Its entries apply after appsettings base/environment and shells base/environment.
`__` becomes `:`, blank string values are allowed, and case/alias collisions are refused. Null/deletion
entries and the eleven service-specific connection prefixes are unsupported. Ordinary
`ConnectionStrings__<name>` entries are supported.

Declare public resource and connection labels in the source configuration before supplying private
values or selecting those references. An overlay-only name cannot become a public target label solely
by passing syntax validation. If the overlay changes feature selection, inspection refuses; edit the
authored selection, run `composition accept`, and inspect again with a fresh capture. The command does
not silently accept that change.

This lane requires its separate host capability and the explicit Workbench enrollment declaration;
other hosts refuse instead of falling back. The safe result identifies
`captured-workbench-json-explicit-environment-v1` and `externalInputs: supplied-intended`. That does not
establish deployment, connectivity or readiness. Private file content, its path and input-derived
fingerprints are excluded from public output, and the original file remains in place. Omitting the
option keeps the file-only operation above. See the
[explicit-input contract](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/189-explicit-environment-inputs/contracts/environment-input-v1.md).

## Restoring a host's package set (`--restore`)

Every command reads the package set already on disk and downloads nothing
([ADR 0076](../../../../docs/adr/0076-persistence-tooling-runs-inside-the-host-closure.md), D10). `--restore`
is the one exception, and the operator has to ask for it: **no other flag implies it, and without it
nothing about this tool changes.**

The case it serves is a host that has never run. A fresh host pointed at a remote feed has an empty install
root and no `store-state.json`, so there is nothing for `list`, `plan` or `script` to resolve against. That
is now reported as itself — `packages-never-reconciled`, exit 3, naming the state file that is absent —
rather than as a missing provider engine.

**When it acts.** Only when `--packages` was not given *and* the host's own
`<host>/.nuplane/store-state.json` records no active package. A host that already records a set is left
exactly as it is; the run says so in one line on stderr and proceeds normally. `--restore` together with
`--packages` is a usage error (exit 2): a `--packages` root is an already-assembled set, with nothing to
populate it from.

**What it reads.** The host's own `appsettings.json`, `appsettings.<environment>.json`, `shells.json`,
`shells.<environment>.json` and `settings/shells.json` (`--environment`, default `Production`), layered in that order through the same JSON
configuration providers the host uses at startup. In a host image with baked packages (a `profile` folder with a
`profile-desired.json`) `profile/shells.json` takes the place of `shells.json`, and the baked packages and their lock
replace every configured feed, exactly as when that image starts. Nothing else is layered:
no environment variables and no command line, because both would be facts about *this* process. A directory
feed's configured path is resolved relative to the `--host` directory, which is where a started host
resolves it from — `NuplaneRestoreOptions.BasePath` anchors it, so the pass leaves this process's own
current directory exactly as the operator had it. Those files are read **inside the worker**, so a
feed's configured `Credentials` value never crosses the process boundary — it appears in no process
argument, no request, and no message.

**What it writes**, and it is the only thing in this tool that writes under a host's directories:

| Path | What lands there |
|---|---|
| `<host>/.nuplane/store-state.json` | The active package set, rewritten by the cycle. Written at this exact path even when the host's configuration names another, because it is the one path this tool reads back. |
| `<host>/.nuplane/store-state.json.lock` | The store lock, held for the cycle and released after it. |
| `<host>/.nuplane/packages/` | Each acquired package, extracted, plus a `.tmp/` staging directory. Whatever the host's own `Nuplane:FeedResolution:PackageInstallRoot` names is used instead when it names one. |

No installed package is deleted. A cycle's cleanup records decisions and removes nothing; the only deletes
are its own staging directory and an extraction that never completed — one carrying no `.nuplane-ready`
marker, which is not an installed package at all.

**Single-point pins only.** Any desired request that names more than one version — a bare package id, a
range such as `[1.0.0,2.0.0)`, a floating `1.*` — refuses the run (exit 2, `restore-unpinned`) and lists
every offender before anything is resolved, downloaded, installed or written. This is what makes the
artifact honest: a restored artifact is byte-identical to the one a started host produces for those same
pins, so `migration-plan.json` records nothing about having been restored, `script-check` needs no special
case, and the frozen `EfToolingHost` contract is untouched. A directory feed takes its version from each
`.nupkg` filename and is pinned by construction; a remote feed needs its include patterns written as
`Package [1.2.3]`.

**Feed credentials: `secrets://env/NAME` only.** A feed's `Credentials` value is a *reference* to a secret,
never the secret, of the form `secrets://<provider>/<name>`. A restore composes **no host DI at all** — it
runs through Nuplane's host-free entry point, with no shell, no container of the host's, and none of the
host's own services — so the only provider it has is Nuplane's built-in `env`, which reads that name from
this process's environment. That one works here exactly as it works in a started host.

Every other provider does not, whatever the started host can do with it. In particular
`secrets://elsa/<name>`, which a running host resolves out of the Secrets module, has nothing behind it in a
restore: the module is not composed, so the reference resolves to nothing and the feed is refused by name.

A feed whose reference could not be resolved is dropped before the first network call rather than contacted
and rejected, and since restoring from whichever feeds remain would assemble a partial set and script it as
if it were the whole one, the run is refused instead (exit 3, `restore-feed-credentials`), naming every such
feed. The check runs on a write-nothing pre-flight, so nothing is downloaded first. The refusal names feeds
only: not the reference, not the provider it named, and never a value.

**Never under a running host.** The store lock is the whole mechanism, and it is Nuplane's: every
reconcile cycle, a host's and a restore's alike, holds an exclusive handle on the lock file beside the
state file. A restore that cannot take it does nothing at all — no read, no resolve, no write — and exits 3
(`restore-store-locked`) saying another process holds the lock, which usually means the host is running.
There is no other liveness detection, and none is attempted.

**Anything less than the whole set is a refusal.** A degraded cycle, or any package that could not be
installed, exits 3 (`restore-incomplete`) listing the failures. A partial package set is never scripted
from.

Two refusals inside a cycle are named for what is actually wrong, because "could not be installed" would
send an operator looking for a package that is right there on the feed. Each carries Nuplane's own message
per package, verbatim, and exits 3:

- `restore-capability-unresolved` — a module declares a capability, such as `ef-provider`, that the host
  has not resolvably selected; the fix is `Nuplane:Capabilities:<name>` in the host's `appsettings.json`.
- `restore-host-version-unsatisfied` — a module depends on a package the host declares under
  `Nuplane:HostProvidedPackages`, and the host's own deps file carries that package at a version outside
  the range the module requires; the fix is a newer host, or a module version whose requirement this host
  satisfies. The worker runs on the host's deps file, so this is checked against the host's versions, not
  the tool's. When the same cycle also refused a module for its capability, that refusal is listed beside
  it under its own stage, so both are fixed from one run.

See [the feeds guide](../../../../docs/host-feeds/failure-modes.md#what-fails-loudly).

On success the run prints one line on stderr — how many packages were installed, where, and which state
file records them — and then proceeds exactly as if the state file had been there all along.

## Provider agreement

`--provider` is authoritative (D4). Whenever the host's shell configuration is found beside its output —
`shells.json` (or that of a baked `profile`) plus `shells.<environment>.json` and `settings/shells.json` when those files exist — the tool compares it
against `--provider` and exits 3 on any disagreement, under **any** selector and not only `--from-host`.

The comparison is **per feature, not per module**. `Workflows.Runtime` alone is backed by several shell
features that each carry their own `Provider` while registering against the same context, so taking any one
of them for the module's would let a correctly configured feature mask a wrongly configured one. Every
offender is listed, by feature name, the selected module(s) it backs, and its configured value; agreement by
one feature of a module never speaks for another.

Which features are compared is decided by `[UsesEfModule("<module>")]` on the feature class:

- A feature that is not enabled in the shell is ignored.
- A feature that declares a `Provider` setting and leaves it unset is compared as the host's provider,
  `Elsa:Persistence:EntityFramework:Provider`, and as `Sqlite` when the host names none.
- A feature that declares **no** `Provider` setting at all — `WorkflowsDashboardPortfolioEntityFrameworkCoreFeature`,
  which reads two modules' contexts and registers migrations for neither — is skipped entirely. It is not
  defaulted to `Sqlite`: the provider of the contexts it reads is decided by the features that register
  their migrations, and those are the ones compared.

The manifest records `host.providerAgreement` as `checked` whenever that configuration was found, and
`not-checked` only when none was found at all. What the check cannot see is stated in the tool's own report
output rather than in the manifest: it reads the host's settings files, not the process
environment a running host additionally consults, so a live host's effective provider can differ from the
one verified here.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Success. |
| 1 | A negative result: `script-check` found a difference, or `validate` found a pending migration. |
| 2 | A usage error or a refusal, including `script --provider Sqlite` and `--connection`. |
| 3 | A resolution failure: the host, a module, a provider engine, or a package set. |
| 4 | A database failure from `apply`, `validate`, `post-migrate`, `hold`, `release` or `status`. |

## What `script-check` reports

A difference is exactly one of two kinds, never both:

- **SQL differs** — at least one `.sql` file's bytes differ from what regenerates. A file whose module
  gained a migration is reported as out of date; one whose migrations did not move is reported as edited,
  because a statement changed and someone has to read it. A `.sql` file the plan does not name is reported
  as an orphan.
- **manifest versions differ, SQL identical** — every statement is byte-identical and `efCoreVersion`,
  `engine.version` or a module's `package.version` moved, which a package upgrade alone explains:
  regenerate and commit, nothing new to apply.

Both exit 1.

## SQLite

`script` refuses SQLite outright (exit 2). EF cannot express an idempotent script for it — SQLite has no
conditional statement to wrap a migration in — and a plain script would sit in the same directory looking
identical to every other file while being unsafe to re-run.

## The workflow engine's file

The `Engine` file first checks the database, and stops without changes when:

- the history holds a migration the file does not know, such as one from a newer Elsa version;
- the version marker in `elsa_engine_store_version` differs from what the latest applied migration wrote, or exists without a migration
  history; or
- `READ_COMMITTED_SNAPSHOT` or `ALLOW_SNAPSHOT_ISOLATION` is off in a SQL Server database, which is the default of a new one. The message
  has the commands that turn them on. The file does not run them, because the first changes how every application in that database reads.

It does not compare the tables themselves, so a missing index or column goes unnoticed. `apply` and `validate` check the same, except that
they accept newer migrations that keep the version. They also refuse a SQL Server database that doesn't exist, and print the
commands that create it.

## PostgreSQL

Run each file with `psql -X -v ON_ERROR_STOP=1 -f <file>`. Without `ON_ERROR_STOP`, `psql` prints an error and still exits 0, so a
pipeline would report success.

The file creates the module's migration history table inside its first transaction, so a failure there leaves nothing behind. Each
migration has a transaction of its own: when a later one fails, the earlier ones stay.

## SQL Server

Run each file with `sqlcmd -i <file>`. The file sets the session options it needs, and stops at the first error with a non-zero exit
code, also without `-b` and `-I`.

The file creates the module's migration history table inside its first transaction, so a failure there leaves nothing behind. Each
migration has a transaction of its own: when a later one fails, the earlier ones stay.

## MySQL

A MySQL `.sql` file carries one `elsa_migrate_<module-slug>` stored procedure, which it creates, calls and
drops. MySQL allows `IF … THEN` only inside a routine, so an idempotent MySQL script has nowhere else to
put its per-migration guards; that is true of any correct idempotent MySQL script, not just this one. Two
consequences for whoever applies it:

- **`CREATE ROUTINE` and `ALTER ROUTINE` are required** on the target database, alongside the usual DDL
  rights — `ALTER ROUTINE` for the file's own leading `DROP PROCEDURE IF EXISTS`, which MySQL
  privilege-checks before it checks whether the routine exists, so a missing grant fails the file on its
  first statement (`ERROR 1370`) rather than part-way through. `EXECUTE` is needed too only on a server
  with `automatic_sp_privileges=0`. `apply` and `validate` need none of them — they run the compiled
  migrations through EF rather than the scripted file.
- **Apply it with a client that understands `DELIMITER`** (the `mysql` CLI, MySQL Workbench). `DELIMITER`
  is a client directive that is never sent to the server; a raw ADO client has to consume it itself.

The file carries no `START TRANSACTION`/`COMMIT`: MySQL commits implicitly on every DDL statement, so the
pair EF emits would promise an atomicity the server cannot deliver. After a failure, the statements before it stay applied.

So the file first looks for tables that a migration still has to create but that already exist. It then stops without changes and names
one of them. After a run that failed half-way, that is a table the failed migration created: restore the backup, or drop the tables
of that migration, before you run the file again. The check does not compare columns or indexes.

Do not run the client with `--force`: it then continues after an error and exits 0.
