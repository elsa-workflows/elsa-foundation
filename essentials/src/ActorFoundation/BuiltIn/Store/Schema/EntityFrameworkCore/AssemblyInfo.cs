using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework;
using Elsa.Specifications.PackageManifest.Generator.Hints;

// The engine supports SQLite and PostgreSQL today. It declares no schema family: elsa_engine_store_version carries one version for the
// whole store, so its rows have no version column (ADR 0102 section 2).
[assembly: EfModule(
    ActorFoundationEfModule.ModuleName,
    typeof(ActorFoundationDbContext),
    HistoryModule = ActorFoundationEfModule.HistoryModuleName,
    Sqlite = typeof(ActorFoundationSqliteDbContext),
    PostgreSql = typeof(ActorFoundationPostgreSqlDbContext),
    DisplayName = "Actor Foundation",
    ConnectsItself = true)]

// Mirrors the [EfModule] name above into elsa-package.json's extensions.efModules; EfModuleDescriptorTests guards that
// the two never drift apart.
[assembly: ManifestExtension("efModules", ActorFoundationEfModule.ModuleName)]
