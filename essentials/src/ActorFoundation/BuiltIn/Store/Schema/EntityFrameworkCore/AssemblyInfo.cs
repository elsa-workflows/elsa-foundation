using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework;
using Elsa.Specifications.PackageManifest.Generator.Hints;

// The engine runs on SQLite and PostgreSQL today. SQL Server and MySQL have its tables, but no store yet (#7095).
// It declares no schema family: elsa_engine_store_version carries one version for the whole store, so its rows have no version
// column (ADR 0102 section 2).
[assembly: EfModule(
    ActorFoundationEfModule.ModuleName,
    typeof(ActorFoundationDbContext),
    HistoryModule = ActorFoundationEfModule.HistoryModuleName,
    Sqlite = typeof(ActorFoundationSqliteDbContext),
    SqlServer = typeof(ActorFoundationSqlServerDbContext),
    PostgreSql = typeof(ActorFoundationPostgreSqlDbContext),
    MySql = typeof(ActorFoundationMySqlDbContext),
    DisplayName = "Actor Foundation",
    ConnectsItself = true)]

// Mirrors the [EfModule] name above into elsa-package.json's extensions.efModules; EfModuleDescriptorTests guards that
// the two never drift apart.
[assembly: ManifestExtension("efModules", ActorFoundationEfModule.ModuleName)]
