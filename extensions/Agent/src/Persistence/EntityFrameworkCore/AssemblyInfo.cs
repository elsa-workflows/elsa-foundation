using Elsa.Agent.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework;
using Elsa.Specifications.PackageManifest.Generator.Hints;

[assembly: EfModule("Agent", typeof(AgentDbContext), HistoryModule = AgentEfModule.HistoryModuleName,
    Sqlite = typeof(AgentSqliteDbContext), SqlServer = typeof(AgentSqlServerDbContext),
    PostgreSql = typeof(AgentPostgreSqlDbContext), MySql = typeof(AgentMySqlDbContext))]
[assembly: ManifestExtension("efModules", "Agent")]
[assembly: EfSchemaFamily(AgentEfModule.SchemaFamily, "Agent", AgentEfModule.SchemaVersion)]
