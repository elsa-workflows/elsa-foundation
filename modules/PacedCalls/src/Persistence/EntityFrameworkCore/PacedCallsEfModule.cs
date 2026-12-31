using Elsa.Persistence.EntityFrameworkCore;

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore;

/// <summary>The names this module's migrations are stored and selected under.</summary>
public static class PacedCallsEfModule
{
    internal const string Name = "PacedCalls";
    public const string HistoryModuleName = "ElsaPacedCalls";

    /// <summary>The version every row is written with. A host that doesn't know a row's version refuses to read it.</summary>
    public const string SchemaVersion = "1.0.0";
    public const string SchemaFamily = "PacedCalls";
    internal static readonly EfSchemaChain Chain = EfSchemaChain.Of(typeof(PacedCallsEfModule).Assembly, SchemaFamily);

    public static string HistoryTableName => EfMigrationsHistory.TableName(HistoryModuleName);
}
