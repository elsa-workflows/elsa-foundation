using Elsa.Persistence.EntityFrameworkCore;

namespace Elsa.AI.Persistence.EntityFrameworkCore;

/// <summary>Stable history identity shared by the built-in provider contexts and module tooling.</summary>
public static class AssistantEfModule
{
    /// <summary>Frozen module name used by the canonical history-table naming convention.</summary>
    public const string HistoryModuleName = "ElsaAI";
    /// <summary>The built-in contexts' history table, also consumed by migration inventory tooling.</summary>
    public static string HistoryTableName => EfMigrationsHistory.TableName(HistoryModuleName);

    internal const string Name = "AI";
    internal const string SchemaFamily = "AI";
    internal const string SchemaVersion = "1.0.0";

    internal const string SessionTableName = "elsa_ai_sessions";
    internal const string MessageTableName = "elsa_ai_messages";
    internal const string SnapshotTableName = "elsa_ai_disclosure_snapshots";
    internal const string ContextTableName = "elsa_ai_context";
    internal const string ProposalTableName = "elsa_ai_proposals";
    internal const string CallKeyTableName = "elsa_ai_call_keys";
    internal const string AuditTableName = "elsa_ai_audit";
    internal const string AuditOwnerTableName = "elsa_ai_audit_owners";
    internal const string AuditSequenceTableName = "elsa_ai_audit_sequence";

    /// <summary>The canonical chain used by metadata readers and host schema-readability tooling.</summary>
    public static readonly EfSchemaChain Chain = EfSchemaChain.Of(typeof(AssistantEfModule).Assembly, SchemaFamily);
}
