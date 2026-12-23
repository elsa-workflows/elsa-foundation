using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework;
using Elsa.Specifications.PackageManifest.Generator.Hints;

[assembly: EfModule(
    "ActorFoundation",
    typeof(ActorFoundationDbContext),
    HistoryModule = ActorFoundationEfModule.HistoryModuleName,
    Sqlite = typeof(ActorFoundationSqliteDbContext),
    PostgreSql = typeof(ActorFoundationPostgreSqlDbContext),
    DisplayName = "Actor Foundation")]

[assembly: ManifestExtension("efModules", "ActorFoundation")]
