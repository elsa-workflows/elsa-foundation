using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework;
using Elsa.Specifications.PackageManifest.Generator.Hints;

// The engine runs on SQLite and PostgreSQL today. SQL Server and MySQL have its tables, but no store yet (#7095).
// It declares no schema family: elsa_engine_store_version carries one version for the whole store, so its rows have no version
// column (ADR 0102 section 2).
[assembly: EfModule(
    EngineEfModule.ModuleName,
    typeof(EngineDbContext),
    HistoryModule = EngineEfModule.HistoryModuleName,
    Sqlite = typeof(EngineSqliteDbContext),
    SqlServer = typeof(EngineSqlServerDbContext),
    PostgreSql = typeof(EnginePostgreSqlDbContext),
    MySql = typeof(EngineMySqlDbContext),
    DisplayName = "Workflow engine",
    ConnectsItself = true)]

// Mirrors the [EfModule] name above into elsa-package.json's extensions.efModules; EfModuleDescriptorTests guards that
// the two never drift apart.
[assembly: ManifestExtension("efModules", EngineEfModule.ModuleName)]
