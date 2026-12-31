# Extension points — Secrets.Persistence.EntityFrameworkCore

EF Core implementation of `ISecretRecordStore`, per accepted
[ADR 0073](../../../../../docs/adr/0073-ef-core-is-the-only-first-party-persistence-family.md).
Workbench catalogs this feature and the default shells enable it.

## Replacement contract

Use one record store backend per shell. See the [host setup and verification guide](README.md#enable)
for provider selection, registration conflicts and how to check the running shell.

`SecretsEntityFrameworkCore` registers `EfSecretRecordStore` as the scoped `ISecretRecordStore`.
A later unkeyed `ISecretRecordStore` registration can override it without warning. Once all services
are registered, verify that `ISecretRecordStore` resolves to an instance whose type is named `EfSecretRecordStore` (an internal type) in a shell scope.

## Shell feature

- **`SecretsEntityFrameworkCoreFeature`**: host-selected provider (`Sqlite` / `SqlServer` / `PostgreSql` / `MySql`), connection string or named connection, schema and pooling. The host must reference the matching EF provider engine; this package does not. The migrate policy is **not** a setting here: it is the host-wide `Elsa:Persistence:EntityFramework:Migrate:Policy`. The former Secrets-only `MigratePolicy` setting is gone (ADR 0076 D8, ADR 0080 D4); a shell that still sets it has the value ignored.

## Lifecycle

- **`EfModuleMigrator<SecretsDbContext>`**: the shared migrator every EF module registers through `AddEfModuleMigrations<TContext>`, one instance registered as `IHostedService` (plain hosts / tests) and CShells `IShellInitializer` (enable and reload, `LifecyclePhase.Prepare`). It calls `EfDatabaseMigrator.ApplyAsync` with the host-wide `EfMigratePolicy`.

## Derived contexts

`SecretsDbContext` is shared model configuration. `SecretsSqliteDbContext`,
`SecretsSqlServerDbContext`, `SecretsPostgreSqlDbContext`, and `SecretsMySqlDbContext` each own a
migrations set.
They are not a mandated application `DbContext` base (framework §2.9).

## Tests

Start with the [feature registration tests](../../../tests/Persistence/EntityFrameworkCore/Tests/SecretsEntityFrameworkCoreFeatureTests.cs)
for record store replacement, backend conflicts and scope. The [persistence test directory](../../../tests/Persistence/EntityFrameworkCore/)
also contains shell reload tests and provider suites. The full CI tier runs the PostgreSQL,
SQL Server and MySQL suites in EF container shards.

## Persisted names

A secret's payload keeps the casing its name was given. The row is keyed by the lowercase name, so names that differ only in casing are the same secret.
