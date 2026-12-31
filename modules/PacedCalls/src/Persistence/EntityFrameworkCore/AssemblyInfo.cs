using Elsa.PacedCalls.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Specifications.PackageManifest.Generator.Hints;

[assembly: EfModule(PacedCallsEfModule.Name, typeof(PacedCallsDbContext),
    HistoryModule = PacedCallsEfModule.HistoryModuleName,
    Sqlite = typeof(PacedCallsSqliteDbContext), SqlServer = typeof(PacedCallsSqlServerDbContext),
    PostgreSql = typeof(PacedCallsPostgreSqlDbContext), MySql = typeof(PacedCallsMySqlDbContext),
    DisplayName = "Paced calls")]
[assembly: EfSchemaFamily(PacedCallsEfModule.SchemaFamily, PacedCallsEfModule.Name, PacedCallsEfModule.SchemaVersion)]
[assembly: ManifestExtension("efModules", PacedCallsEfModule.Name)]
