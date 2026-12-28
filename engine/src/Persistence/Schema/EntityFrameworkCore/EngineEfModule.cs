using Elsa.Persistence.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;

/// <summary>Names shared by the workflow engine contexts and their migrations.</summary>
public static class EngineEfModule
{
    public const string ModuleName = "Engine";
    public const string HistoryModuleName = "ElsaEngine";

    /// <summary>
    /// The version of what the engine writes. An application refuses a store with another version, so that it never misreads newer data.
    /// A change here is a migration.
    /// </summary>
    internal const int StoreSchema = 3, MessageProtocol = 160, JournalCodec = 1;

    public static string HistoryTableName => EfMigrationsHistory.TableName(HistoryModuleName);
}
