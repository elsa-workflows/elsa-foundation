using Elsa.AI.Persistence.EntityFrameworkCore;
using Elsa.AI.Persistence.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Specifications.PackageManifest.Generator.Hints;

[assembly: EfModule("AI", typeof(AssistantDbContext), HistoryModule = AssistantEfModule.HistoryModuleName,
    Sqlite = typeof(AssistantSqliteDbContext), SqlServer = typeof(AssistantSqlServerDbContext),
    PostgreSql = typeof(AssistantPostgreSqlDbContext), MySql = typeof(AssistantMySqlDbContext))]
[assembly: ManifestExtension("efModules", "AI")]
[assembly: EfSchemaFamily(AssistantEfModule.SchemaFamily, "AI", AssistantEfModule.SchemaVersion)]
[assembly: EfSchemaContent(AssistantEfModule.SchemaFamily, typeof(AssistantSessionRow), nameof(AssistantSessionRow.Payload), nameof(AssistantSessionRow.PausedTurnPayload),
    nameof(AssistantSessionRow.PendingAuditsPayload))]
[assembly: EfSchemaContent(AssistantEfModule.SchemaFamily, typeof(AssistantMessageRow), nameof(AssistantMessageRow.Payload))]
[assembly: EfSchemaContent(AssistantEfModule.SchemaFamily, typeof(AssistantContextRow), nameof(AssistantContextRow.Payload))]
[assembly: EfSchemaContent(AssistantEfModule.SchemaFamily, typeof(AssistantProposalRow), nameof(AssistantProposalRow.Payload))]
[assembly: EfSchemaContent(AssistantEfModule.SchemaFamily, typeof(AssistantAuditRow), nameof(AssistantAuditRow.Payload))]
[assembly: EfSchemaIntegrity(AssistantEfModule.SchemaFamily, typeof(AssistantDisclosureSnapshotRow), nameof(AssistantDisclosureSnapshotRow.Canonical),
    "The canonical text a disclosure digest was taken over; it is kept byte-identical and verified against its digest, never upcast.")]
