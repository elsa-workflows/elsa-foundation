# EF migration tooling

Convention for first-party EF modules under accepted
[ADR 0073](../../docs/adr/0073-ef-core-is-the-only-first-party-persistence-family.md).

## Every module (#1669)

Every first-party EF module ships one migration set per provider (Sqlite, SqlServer, PostgreSql, MySql),
compiled into the module assembly under `Migrations/<Context>/<Provider>/`, with its own history table.
`tools/ef/Elsa.EntityFrameworkCore.Tooling` is the shared design-time startup project: it holds the provider
engines and one `ModuleDesignTimeFactory` line per provider-derived context. Add a line there when a module
gains a context. `module-migrate.sh` also builds this same project as the `--host` it points the
`dotnet elsa persistence` CLI at (#1878) — every first-party module and every provider engine, in one place.

```bash
bash tools/ef/generate-module-migrations.sh [context-regex]   # regenerate Initial before the cutoff, see below
bash tools/ef/generate-module-migrations.sh --add MigrationName context-regex # only once 4.0 has shipped, see below
bash tools/ef/module-migrate.sh pending                        # CI-safe: fails on an unmigrated model change
bash tools/ef/module-migrate.sh apply PostgreSql --connection-env ELSA_EF_CONNECTION # out-of-process apply, every module except the engine
bash tools/ef/module-migrate.sh validate PostgreSql --connection-env ELSA_EF_CONNECTION
bash tools/ef/module-migrate.sh script PostgreSql db/migrations  # reviewable SQL, no database needed
bash tools/ef/module-migrate.sh script-check db/migrations       # CI-safe: fails on edited/stale SQL
```

The generator matches the entire context name. Omitting the filter selects every listed context.
An empty or invalid filter stops the command. Before removing files, the generator checks that
each selected set has one Initial migration, its designer and a matching snapshot. A duplicate
snapshot, an additional migration for that context or an unrecognized designer in the same
project stops regeneration. Restore any missing migration designers before regenerating.
Use `--add` to extend an existing migration history.
Regenerate locally. A separate design-time build omits old migrations and lists compiled
factories before replacing any files. CI checks the public API on the normal build, including
the migrations. Save local edits first. Scaffolding failures after file removal do not
restore the old files.

`apply`, `validate`, `script` and `script-check` are thin shims (#1878) over the `dotnet elsa persistence`
CLI (`hosts/src/Cli`, [spec 171](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/171-persistence-script-cli/spec.md)) rather than a second
implementation of the same behavior; they no longer drive `dotnet ef` themselves. `pending` alone still does,
because it needs no host closure, only this tooling project's own compiled model. `[modules]` selects by the
CLI's own canonical module names (`dotnet elsa persistence list`), comma-separated — not the context-name
regex this script used to take — and defaults to every module except the engine (`Engine`). A host finds the
engine's database through settings of its own, so run it by name, with its own connection and the same `--schema`, if any.

### Schema changes for 4.0

Every 4.0 context ships one `Initial` migration per provider. Until the first supported database or the first release
candidate, whichever comes first, a justified simplification, fix or optimization can go through normal independent
review and CI without separate release-owner approval. [Owner decision, 31 December 2026](https://github.com/elsa-workflows/elsa-foundation/issues/2559#issuecomment-8266540141).

1. Explain the problem and show how the change helps. For a performance change, compare the affected query or workload
   before and after. Keep the change separate from mechanical moves.
2. Regenerate `Initial` only for affected contexts and providers, for example
   `bash tools/ef/generate-module-migrations.sh 'EngineMySqlDbContext'`. Review the SQL and test a fresh install and
   the affected behavior on each changed provider. `ModuleMigrationTests` checks the single migration, model and snapshot.
   For Identity's OpenIddict contexts use their own design-time factories with `dotnet ef` and run `OpenIddictStoreEnginesTests`.
3. Add a [stored-data change note](../../docs/serialization.md#changing-what-is-stored) in
   `foundation/Persistence/tests/EntityFrameworkCore/Migrations/Tests/StoredData/Changes`. Include one line per affected
   provider in the second section, using the migration folder's exact repository path. For example, a MySQL-only fix
   could use the following note.

   ```markdown
   ## What changes and why

   Index pending commands so the inbox poll does not scan every waiting message.

   ## What happens to stored data

   - Recreate `engine/src/Persistence/Schema/EntityFrameworkCore/Migrations/Engine/MySql`

   Earlier MySQL databases have the old migration ID. Install this build on a fresh database.
   ```

   Use `- New` instead of `- Recreate` for a new migration folder. A regenerated `Initial` has a new ID.
   Databases that applied the old one must be recreated separately. This rule never authorizes deleting a database.
   A note may also cover changes to stored content under the [serialization rules](../../docs/serialization.md#changing-what-is-stored).

Keep `tools/ci/schema_freeze.py` enabled. Moving a module or renaming a class, namespace or context alone needs no note.
Leave existing entity names in the snapshots alone. EF compares the tables.

**At the cutoff**, set `FROZEN = True` in that check on `main` before supporting the database or cutting the candidate.
From then through 4.0, a note cannot authorize a change. Paced Calls stays outside the freeze while it is a preview
module. Remove it from `PREVIEW_MODULES` when it becomes stable. After the stable release, add migrations with
`--add` under the [release checklist](../../docs/contributing/releasing.md#release). Never rewrite a shipped migration.

The generator rewrites the few provider-package calls EF emits so modules stay provider-free. It uses the `dotnet-ef`
version that `.config/dotnet-tools.json` pins.

At runtime each EF shell feature registers `EfModuleMigrator<TContext>` for its context. It runs on shell
activation (`IShellInitializer`) and plain host start, applying migrations under `EfMigrateOptions.Policy =
AutoMigrate` (the default) or refusing a stale database under `Validate`, which is the mode to use when an
operator applies migrations out of process first. All Runtime participants share one context and one
`__EFMigrationsHistory_ElsaRuntime` history. `foundation/Persistence/tests/EntityFrameworkCore/Migrations` proves
the model/migration match on all four providers and a fresh install of every module into one database on
SQLite (fast gate) and on SQL Server, PostgreSQL and MySQL (Testcontainers).

That policy is configuration, not code: set `Elsa:Persistence:EntityFramework:Migrate:Policy` (environment
variable `Elsa__Persistence__EntityFramework__Migrate__Policy`) to `Validate` in the deployment a pipeline
migrates, and leave it unset everywhere else. A value that names neither policy fails the host rather than
falling back to auto-migrate. See
[foundation/Persistence/src/EntityFrameworkCore/README.md](../../foundation/Persistence/src/EntityFrameworkCore/README.md#choosing-the-policy-operator-setting).

## Reviewable SQL scripts (`script` / `script-check`)

A DBA-controlled pipeline does not run `database update` against production; it reviews SQL and runs it
itself. `script` produces exactly that, from the same context enumeration every other command uses:

```bash
bash tools/ef/module-migrate.sh script SqlServer db/migrations
bash tools/ef/module-migrate.sh script PostgreSql db/migrations
bash tools/ef/module-migrate.sh script MySql db/migrations
```

**Layout: flat, ordered `<output-dir>/NN-<slug>.sql` files plus one `migration-plan.json`** (#1878) — the
CLI's own artifact, not the `<output-dir>/<Module>/<Provider>.sql` tree this script wrote before it became a
shim: a DBA pipeline applies files in the order they are named, and the manifest is what `script-check` reads
back rather than a directory listing. See the CLI's own [README](../../hosts/src/Cli/Elsa.Cli/README.md) for the exact
shape.

Every file is generated idempotent, which means:

- It is **safe to re-run**: each migration in it is wrapped in a check against that module's own
  migrations-history table, so a migration already recorded there is skipped rather than re-applied.
- It **records what it applied** into that same per-module `__EFMigrationsHistory_*` table — Runtime's is
  `__EFMigrationsHistory_ElsaRuntime`, Activities Design's is `__EFMigrationsHistory_ElsaActivitiesDesign`,
  and each script names its own. That is the table a host started with
  `Elsa:Persistence:EntityFramework:Migrate:Policy=Validate` reads when it decides whether the database is
  up to date, so applying the script and starting the host in `Validate` agree by construction.
- It needs **no database to generate**: the design-time factories bind a placeholder connection unless
  `ELSA_EF_CONNECTION` names a real one, and scripting never opens it.

**MySQL scripts carry a stored procedure, and applying one needs routine privileges.** MySQL allows
`IF … THEN` only inside a routine, so an idempotent MySQL script has nowhere else to put its per-migration
guards: each file drops and recreates one `elsa_migrate_<module-slug>` procedure, calls it, and drops it
again. That is inherent to idempotent SQL on MySQL, not a choice this tool made — Pomelo's generator does
the same — but it is an operator-visible prerequisite. The identity applying a MySQL artifact needs, on the
target database and in addition to the usual DDL rights:

- **`CREATE ROUTINE`**, for the `CREATE PROCEDURE`.
- **`ALTER ROUTINE`**, for the file's own leading `DROP PROCEDURE IF EXISTS` — which recovers a database
  from a run that failed part-way — because MySQL checks that privilege before it checks whether the
  routine exists. Without it the file fails on its first statement (`ERROR 1370`), before any DDL runs.
- **`EXECUTE`** only on a server with `automatic_sp_privileges=0`; the default `ON` grants the definer
  `EXECUTE` on the routine it just created, which is what the file's `CALL` uses.

The file also carries no `START TRANSACTION`/`COMMIT`: MySQL commits implicitly on every DDL statement, so
the pair EF emits would promise an atomicity the server cannot deliver. `DELIMITER` lines in the file are a
client directive — the `mysql` CLI and MySQL Workbench consume them and never send them — so apply a MySQL
artifact with a client that understands `DELIMITER`. Validated on `mysql:8.4.11`, which is the image every
MySQL suite in this repository pins; the provider's stated floor is MySQL 8.0
([spike](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/ef-core-persistence/mysql-provider-spike.md)), and nothing below 8.4.11 has
been exercised here.

**SQLite is refused, not scripted.** EF cannot generate an idempotent script for SQLite
(`SqliteHistoryRepository.GetEndIfScript` throws `NotSupportedException`, because SQLite has no
conditional statement to wrap a migration in), and a plain script would sit in the same tree looking like
every other file while being unsafe to re-run. `script Sqlite` therefore exits 2 and says so. A SQLite
database is brought up to date with `module-migrate.sh apply Sqlite --connection-env ELSA_EF_CONNECTION`, or by a host on the
`AutoMigrate` default.

### Keeping the committed SQL honest

`script-check` regenerates the committed artifact from its own `migration-plan.json` and diffs against it —
no `<Provider>` or module selector of its own, because the committed plan already says what it targets:

```bash
bash tools/ef/module-migrate.sh script-check db/migrations
```

A CI job would call exactly that, once per committed artifact directory, after `dotnet tool restore` —
nothing else is wired up here. It catches the two silent failures that matter: SQL hand-edited after review,
and a model change merged without a regenerated script. The second one is caught because the command builds
the tooling project — and with it every module — before it checks anything, so it compares against the
current model, not a stale assembly.

### Where the SQL is committed

This repository does not commit generated `.sql`. A team that reviews SQL commits the directory `script`
writes — conventionally `db/migrations/<provider>/` — because that is what makes the change reviewable: the
schema diff shows up in the pull request next to the model change that caused it, a DBA approves the
statements before anything runs, and `script-check` in CI proves the committed files are still what the
model generates.

## Layout

- **Module package** (`modules/<Name>/src/Persistence/EntityFrameworkCore/`): `*DbContext` + derived
  provider contexts + `Migrations/<Provider>/`. References EF Core + Relational only. This is the
  assembly Nuplane loads at apply time.
- **Design-time startup project** (`tools/ef/Elsa.EntityFrameworkCore.Tooling/`): one
  `ModuleDesignTimeFactory` line per provider-derived context, the provider PackageReferences, and
  `Microsoft.EntityFrameworkCore.Design`. One project for every module; #1878 retired the last
  module-owned one (Secrets').
- **Policy package** (`foundation/Persistence/src/EntityFrameworkCore/`): history table name, provider guard,
  AutoMigrate vs Validate. No provider engines.

## Command shape

Always pass `--startup-project` as the shared tooling project and `--project` as the module, so generated
files compile into the assembly Nuplane loads at apply time.

History table: `EfMigrationsHistory.TableName("<Module>")` → `__EFMigrationsHistory_<Module>`.
It comes from the module's own `[EfModule]` declaration, not from a magic base-context property.

## Applying out of process

Applying and validating any module goes through the same commands:

```bash
bash tools/ef/module-migrate.sh pending 'Secrets.*'
bash tools/ef/module-migrate.sh apply PostgreSql --connection-env ELSA_EF_CONNECTION Secrets
bash tools/ef/module-migrate.sh validate PostgreSql --connection-env ELSA_EF_CONNECTION Secrets
```

The connection is never an argument: `--connection-env NAME` reads it from the environment and
`--connection-stdin` reads it from stdin. A module that declares a post-migration action is repaired with
`dotnet elsa persistence post-migrate --host <host>`, which has no shim command. An operator with a packaged
host runs the CLI against the host for all of these.

## What the checks mean

The checks cover different failure classes:

- `pending` runs `migrations has-pending-model-changes` for every matched module context. It compares the
  current EF model with that context's committed model snapshot and does not inspect database
  history. A failure means a migration is missing from source; it is not proof that a database has
  unapplied migrations.
- `apply` applies the compiled migrations missing from each selected module's
  `__EFMigrationsHistory_*` table, then audits that module's declared post-migration actions and fails
  closed — naming `dotnet elsa persistence post-migrate` — when one is required. The migrations are
  applied either way; what the refusal withholds is the claim that the database is ready.
- `post-migrate` is the only command that runs a post-migration action. No
  first-party module declares one today.
- Runtime `Elsa:Persistence:EntityFramework:Migrate:Policy=Validate` calls EF's
  pending-database-migration check and fails closed when the database history is behind. Both
  runtime policies then audit the module's declared post-migration actions (`IEfPostMigrationAction`)
  and fail closed naming `dotnet elsa persistence post-migrate` when a repair is still required. Neither
  runtime path runs an action, and neither replaces the source/model `pending` check.

## Deployment and rollback boundary

Name the provider and the modules explicitly, and point `--connection-env` at the variable carrying the
target database's connection string. Before applying to a deployment database, take a backup, quiesce
writes, and run `pending`. Use a short-lived least-privilege deployment identity with the DDL rights
needed for that provider — on MySQL that includes `CREATE ROUTINE` and `ALTER ROUTINE`, because an
idempotent MySQL script applies its guards through a stored procedure (see above) — and after the schema is
verified, run the application with its least-privilege runtime identity. `apply` and `validate` need no
routine privileges on any provider: they run the compiled migrations through EF, not the scripted artifact.

After `apply` succeeds, verify the selected database's per-module `__EFMigrationsHistory_*` tables
contain the expected migration IDs and that the expected table shapes are present before deploying the
application with `Elsa:Persistence:EntityFramework:Migrate:Policy=Validate`. If `apply` reports a required
post-migration action, run it and re-run `validate`; a host under `Validate` refuses to start until it is
clear. If `pending` or `apply` fails, stop the rollout and inspect both the provider schema and history
before retrying; a failed command is not deployment proof.

Prefer additive/expand-contract schema changes so an application binary can be rolled back only
after compatibility is checked. Do not blindly run a down-migration as an application rollback: it can
fail or lose data. Use a verified backup restore or a forward migration for schema recovery; treat application rollback and schema recovery as separate decisions.

Runtime (in-process) apply after CShells enable or reload uses the same `EfMigratePolicy` /
`EfDatabaseMigrator` path as a plain host, through the shared `EfModuleMigrator<TContext>`. That is
not a substitute for this out-of-process tool.
