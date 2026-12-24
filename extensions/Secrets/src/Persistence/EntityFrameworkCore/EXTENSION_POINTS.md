# Extension points — Secrets.Persistence.EntityFrameworkCore

EF Core implementation of `ISecretRepository`, per accepted
[ADR 0073](../../../../../docs/adr/0073-ef-core-is-the-only-first-party-persistence-family.md).
Workbench catalogs this feature and the default shells enable it.

## Replacement contract

Use one repository backend per shell. See the [host setup and verification guide](README.md#enable)
for provider selection, registration conflicts and how to check the running shell.

`SecretsEntityFrameworkCore` registers `EfSecretRepository` as the scoped `ISecretRepository`.
A later unkeyed `ISecretRepository` registration can override it without warning. Once all services
are registered, verify that `ISecretRepository` resolves to `EfSecretRepository` in a shell scope.

Inject `ISecretRepository` and call `ListPageAsync` through the inherited `IPagedSecretRepository`
contract. Use the same EF instance as `IRevisionAwareSecretRepository` for revision checks.
EF registers neither interface separately.

## Shell feature

- **`SecretsEntityFrameworkCoreFeature`**: host-selected provider (`Sqlite` / `SqlServer` / `PostgreSql` / `MySql`), connection string or named connection, schema and pooling. The host must reference the matching EF provider engine; this package does not. The migrate policy is **not** a setting here: it is the host-wide `Elsa:Persistence:EntityFramework:Migrate:Policy`. The former Secrets-only `MigratePolicy` setting is gone (ADR 0076 D8, ADR 0080 D4); a shell that still sets it has the value ignored.

## Lifecycle

- **`EfModuleMigrator<SecretsDbContext>`**: the shared migrator every EF module registers through `AddEfModuleMigrations<TContext>`, one instance registered as `IHostedService` (plain hosts / tests) and CShells `IShellInitializer` (enable and reload, `LifecyclePhase.Prepare`). It calls `EfDatabaseMigrator.ApplyAsync` with the host-wide `EfMigratePolicy` and then audits this module's declared post-migration actions. The Secrets-specific `SecretsEfMigrationHostedService` it replaces was retired in #1877.

## Post-migration action

- **`SecretsProjectionReindex`** (`IEfPostMigrationAction`): declared on this assembly's `[EfModule(... PostMigration = ...)]`. Its audit is read-only and runs after every apply under both migrate policies; a database with legacy projection rows fails closed naming `dotnet elsa persistence post-migrate --modules Secrets --provider <provider>`. Nothing ever runs the reindex automatically — `post-migrate` is the only caller of `RunAsync`.

## Derived contexts

`SecretsDbContext` is shared model configuration. `SecretsSqliteDbContext`,
`SecretsSqlServerDbContext`, `SecretsPostgreSqlDbContext`, and `SecretsMySqlDbContext` each own a
migrations set.
They are not a mandated application `DbContext` base (framework §2.9).

## Tests

Start with the [feature registration tests](../../../tests/Persistence/EntityFrameworkCore/Tests/SecretsEntityFrameworkCoreFeatureTests.cs)
for repository replacement, backend conflicts and scope. The [persistence test directory](../../../tests/Persistence/EntityFrameworkCore/)
also contains shell reload tests and provider suites. The full CI tier runs the PostgreSQL,
SQL Server and MySQL suites in EF container shards.

## Persisted names

The Secrets family reads v1 and v2 payloads. V2 retains technical-name casing while the physical identity remains lowercase. `SecretsV1Upcaster` preserves existing lowercase payloads unchanged. Writes follow the existing [schema finalization protocol](../../../../../docs/adr/0078-workflow-executions-are-virtual-actors-and-cluster-membership-is-a-foundation-contract.md): lowercase v1 writes continue during rollout, and mixed-case names require finalized v2. No physical migration is added.
