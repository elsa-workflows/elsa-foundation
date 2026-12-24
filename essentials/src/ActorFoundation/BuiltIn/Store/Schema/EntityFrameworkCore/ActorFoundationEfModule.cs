using Elsa.Persistence.EntityFramework;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;

/// <summary>Names shared by the Actor Foundation contexts and their migrations.</summary>
public static class ActorFoundationEfModule
{
    public const string ModuleName = "ActorFoundation";
    public const string HistoryModuleName = "ElsaActorFoundation";

    /// <summary>
    /// The version of what the engine writes. An application refuses a store with another version, so that it never misreads newer data.
    /// A change here is a migration.
    /// </summary>
    internal const int StoreSchema = 3, MessageProtocol = 160, JournalCodec = 1;

    public static string HistoryTableName => EfMigrationsHistory.TableName(HistoryModuleName);
}
