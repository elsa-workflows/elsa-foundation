# Elsa.Secrets.Persistence.EntityFrameworkCore

The [Workbench default shell](../../../../../server/apps/Elsa.Workbench.Host/shells.json),
its Production overlay and the [Docker Compose reference host](../../../../../docker/compose/elsa-workbench.shells.json)
already enable `SecretsEntityFrameworkCore`. Workbench uses SQLite by default. The Compose
configuration selects PostgreSQL.

The full CI tier includes the PostgreSQL composition suite and the SQL Server and
[MySQL tests](../../../tests/Persistence/EntityFrameworkCore/MySql/Tests) in its EF container
shards for nightly and manual runs. MySQL has had its own migration chain since #1755.

## Governing decision

Accepted [ADR 0073](../../../../../docs/adr/0073-ef-core-is-the-only-first-party-persistence-family.md)
makes EF Core the only first-party durable persistence family. The
[completion ledger](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/ef-core-persistence-completion-ledger.md)
records the switch to EF Core by default (#1763) and removal of the Groundwork backend (#1764).

## Enable

To add EF persistence to a custom host that uses `Elsa.Secrets`, reference
`Elsa.Secrets.Persistence.EntityFrameworkCore` and the
[provider package](../../../../../essentials/src/Persistence/EntityFramework/README.md#supported-providers)
for your database. A host can reference several provider packages, as Workbench does with
all four. The feature's `Provider` setting selects one derived `SecretsDbContext` for the shell.

Use one Secrets repository backend per shell. EF registration checks the first unkeyed
`SecretRepositoryBackend` registered as an instance. It does not evaluate factories.
If that instance names a different backend, registration throws an `InvalidOperationException`
naming both backends. Otherwise, EF replaces all unkeyed `ISecretRepository` registrations.

In a CShells host, include the module assembly in feature discovery and enable
`SecretsEntityFrameworkCore` alongside `Secrets` in `shells.json`. The example uses a separate
SQLite file. For persistence alone, omit `SecretsApi`. To expose the API in a web host,
reference `Elsa.Secrets.Api` and make sure feature discovery finds `SecretsApiFeature`
and its dependency, `ApiCapabilitiesFeature`.

```json
{
  "CShells": {
    "Shells": {
      "default": {
        "Features": {
          "Secrets": {},
          "SecretsApi": {},
          "SecretsEntityFrameworkCore": {
            "Provider": "Sqlite",
            "ConnectionString": "Data Source=elsa-secrets.db"
          }
        }
      }
    }
  }
}
```

`ConnectionName` looks up `ConnectionStrings:<name>` when `ConnectionString` is omitted.

In a plain .NET host, call `AddSecrets()` and `AddSecretsEntityFrameworkCore(options)` on the
service collection.

For a package feed, load the module and keep `SecretsEntityFrameworkCore` enabled in the shell.
Include the shell's provider in the [Nuplane provider selection](../../../../../docs/host-feeds/pinning-and-closures.md#selecting-the-ef-provider-engine).
Preserve the `HostIntegrated` loading mode for the dependency closure declared in
[`nuplane.json`](nuplane.json). A host override must not switch it to collectible loading.

Configuration and host readiness alone do not establish activation. To verify activation in
any running shell, create a scope from the shell's service provider. Check that
`ISecretRepository` resolves to `EfSecretRepository` and that `SecretsDbContext` uses the
intended provider. For a SQLite example, see `AssertSchemaAndRepositoryAsync` in
[`SecretsEntityFrameworkCoreShellReloadTests.cs`](../../../tests/Persistence/EntityFrameworkCore/Tests/SecretsEntityFrameworkCoreShellReloadTests.cs).

The migrate policy is the host-wide `Elsa:Persistence:EntityFramework:Migrate:Policy`
(`AutoMigrate` by default, or `Validate` to fail when migrations are pending), the same key every
other EF module reads — see
[the persistence README](../../../../../essentials/src/Persistence/EntityFramework/README.md#choosing-the-policy-operator-setting).
It applies when the feature is enabled **and** when CShells reloads the shell
(`IShellInitializer`); a plain host uses the same instance as `IHostedService`. A shell that needs a
different policy from its neighbours sets that key under its own `Configuration` node.

> **Behaviour change (#1877, #2566).** The Secrets-only `SecretsEntityFrameworkCore:MigratePolicy`
> setting is gone. CShells' binder never reads a configuration key that has no matching property, so a
> shell that still sets it is not refused: the value is ignored. Set the host-wide key instead.

## Schema

Table `elsa_secrets`. Key: `TenantId` + `NormalizedName` + `Tombstone`. Projected list/search columns
carry the searchable and filterable values. Full `Secret` document in `Payload`.
OCC is an explicit `ConcurrencyToken` stamped on save — **not** cross-provider
`IsRowVersion()` (Sqlite inserts NULL). On Sqlite, `MaxActiveVersionExpiresAt` is
stored as UTC ticks (`INTEGER`) so active-only expiry comparisons translate.

A soft delete frees the name. `Tombstone` is empty for the secret that holds a name and is the
secret's id once it is deleted, so the key admits one row holding each tenant's name and any number
of deleted secrets beside it, each with its versions. Deleting moves the row out of the empty
tombstone in one save, guarded by the row's revision; a new secret then takes the name with an id
and versions of its own. Lookups by name return the secret holding it, or, when none does, a deleted
one, so a reader can tell "deleted" from "never existed". This is a plain key on every provider:
no filtered index, which MySQL lacks, and no dependence on how a provider treats nulls in a unique
index. The `FreeNameOnDelete` migration gives rows that were already deleted the tombstone
`-deleted-before-reuse`, because their ids live in the JSON payload and a migration cannot read them
there without raw SQL, which a host-configured schema cannot redirect. On MySQL the key moves in one
raw `ALTER TABLE`: `MySql.EntityFrameworkCore` generates no SQL for `DropPrimaryKey` or `AddPrimaryKey`,
so a migration relying on them applies and is recorded while the old key stays. MySQL refuses a
configured schema, so raw SQL cannot be misdirected there.

Stop every host on a build from before `FreeNameOnDelete` before applying it. Such a host knows no
tombstone, so a secret it deletes afterwards stays in the row that holds its name, and the name stays
taken. Host startup then fails closed naming `post-migrate`, whose `SecretsProjectionReindex` moves
that row under the secret's id, which frees the name.

A secret's tenant id, name and id together are limited to 450 characters
(`SecretNameConstraints.MaximumKeyLength`) on every provider, because the row a delete writes is keyed
by all three, and 450 UTF-16 characters are the 900 bytes SQL Server allows a clustered key. Generated
ids have 11 characters, so a tenant id and a name have 439 between them. A create past the limit is
refused with a validation error that names the longest name the tenant can have, so a secret created
since this limit was introduced can always be deleted.

Known limits, all on SQL Server only, where the key is bounded at 900 bytes; PostgreSQL, MySQL and
SQLite have no such bound here, so the audit does not check key length:

- A live secret created before this limit, whose tenant id and name together have 440 to 450
  characters, cannot be deleted: the row its delete writes is refused. Shorten or recreate it.
- `FreeNameOnDelete` fails loudly for an already-deleted row whose tenant id and name together exceed
  429 characters, because its 21-character `-deleted-before-reuse` tombstone takes the key past 450.
  Shorten or remove that row by hand, then apply the migration again.
- `post-migrate` cannot repair a 440-to-450-character row of that kind that an older host deleted in
  place, because the row it would move the secret to is refused. `SecretsProjectionReindex` then
  fails with a `SecretsProjectionException` that names the tenant and secret name and rolls back its
  batch. Shorten or remove that row by hand and rerun `post-migrate`. Only SQL Server's key-length
  refusal (error 1946) is reported this way; any other failure of a move, such as a deadlock, a timeout
  or a lost concurrency race, propagates as itself and also rolls back the batch.

Derived contexts: `SecretsSqliteDbContext`, `SecretsSqlServerDbContext`,
`SecretsPostgreSqlDbContext`, and `SecretsMySqlDbContext`. Each has its own
`Migrations/<Provider>/` folder and `ModelSnapshot`.
History table: `__EFMigrationsHistory_ElsaSecrets`.

### Persisted text projections

Case-insensitive search and Type/Store/Scope lookup keys use the Elsa-owned
`elsa-secrets-unicode-ordinal-ignore-case-v1-bcbcc4bf0951b182137ed0f42681f30bafda7777f500c42203cf58bb7e4eaaa1`
projection. Its generated table is pinned to Unicode 16 plus the 26 mappings observed on the .NET
10 development host when Phase 1 began writing rows. Phase 1's runtime casing API did not define
portable bytes: .NET can consume different Unicode data on different operating systems. Runtime
casing APIs are no longer used, so changing a host runtime or its Unicode data cannot silently
change newly persisted keys.

Before upgrading a database written by the pre-contract Phase 1 pilot, quiesce writers, apply the
migrations, and then run the declared post-migration action:

```bash
dotnet elsa persistence apply       --modules Secrets --provider <provider>
dotnet elsa persistence post-migrate --modules Secrets --provider <provider>
```

`SecretsProjectionReindex` rewrites the stored projection columns and document copies from the
authoritative `Secret` payload in bounded keyset transactions over the whole key
`(TenantId, NormalizedName, Tombstone)` while preserving concurrency tokens. Rows created on a host
whose runtime casing data differed from this pinned table otherwise remain unreadable through
canonical lookups. Host startup — and `apply`/`validate` — audit every row in bounded, read-only
keyset pages over the same key and fail closed naming `post-migrate` instead of silently serving a
partially readable store. A deleted secret still in the row that holds its name, which a host on a
build from before `FreeNameOnDelete` leaves, makes `post-migrate` required in the same way, and the
reindex moves it under the secret's id. A live secret under a tombstone fails closed as a damaged
row. No command ever reindexes as a side effect; only `post-migrate` does (ADR 0076 D8).

The mapping deviates from plain Unicode 16 only at the exact, exhaustively tested boundary `U+017F`
and `U+16EBB` through `U+16ED3`. This module persists projected text rather than a separate
comparison key. Any future projection change requires a new algorithm id, an explicit data
migration/backfill, and compatibility tests; editing v1 in place is forbidden.

## Generate and apply migrations

See [tools/ef/README.md](../../../../../tools/ef/README.md). Nothing here uses a module-owned tooling
project any more: #1878 retired it, and this module's design-time factories live in the shared
`tools/ef/Elsa.EntityFrameworkCore.Tooling` startup project with every other module's.

The repository pins `dotnet-ef` in `.config/dotnet-tools.json`; run `dotnet tool restore` from
the repository root. An executable `.tools/dotnet-ef` is an explicit override for an operator
checkout, while a stale global `dotnet-ef` is never preferred over the repository manifest.

This module is the one that keeps a historical migration chain on Sqlite, SqlServer and PostgreSql, so a
model change adds a named migration to each of those rather than regenerating an `Initial`:

```bash
bash tools/ef/generate-ef-migrations.sh <MigrationName>
```

Out of process (no host):

```bash
bash tools/ef/module-migrate.sh pending 'Secrets.*'
bash tools/ef/module-migrate.sh apply Sqlite --connection-env ELSA_EF_CONNECTION Secrets
dotnet elsa persistence post-migrate --host <host> --provider Sqlite --modules Secrets \
  --connection-env ELSA_EF_CONNECTION
```

`pending` is `dotnet ef migrations has-pending-model-changes` per derived context. `apply` applies the
compiled migrations missing from `__EFMigrationsHistory_ElsaSecrets`, then audits this module's declared
projection reindex and fails closed naming `post-migrate` rather than running it. Runtime AutoMigrate /
Validate uses the same compiled migrations in this module, but the checks are different: `pending`
compares the source model to its snapshot without reading database history, whereas runtime
`Validate` checks whether the selected database has unapplied compiled migrations; both runtime
policies also reject legacy projection bytes until the operator reindex completes. Recommended
deployment order is `pending`, backup/quiesce, provider-specific `apply`, `dotnet elsa persistence
post-migrate` for any action the apply reports as required, history/table-shape verification, then
application startup with `Elsa:Persistence:EntityFramework:Migrate:Policy=Validate`.

For deployment boundaries, name the provider and the modules explicitly, point `--connection-env` at
the variable carrying the target database's connection string, use a short-lived least-privilege
migration identity, and a least-privilege runtime identity after verification. Keep
`SecretsEntityFrameworkCore` enabled as the shell's only Secrets persistence feature.
Verify the `__EFMigrationsHistory_ElsaSecrets` history table and the `elsa_secrets` table
shape before rollout. Stop on any failure and inspect the database before retrying. Keep schema
changes additive where possible and roll back application code only after compatibility is checked.
Never blindly down-migrate. `WidenLookupKeys.Down` narrows SQL Server/PostgreSQL lookup columns to 64
characters, so longer values can make rollback fail or lose data. Restore a verified backup or
ship a forward migration for schema recovery.
