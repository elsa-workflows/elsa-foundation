using Elsa.Persistence.EntityFramework;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;

/// <summary>Names shared by the Actor Foundation contexts and their migrations.</summary>
public static class ActorFoundationEfModule
{
    public const string HistoryModuleName = "ElsaActorFoundation";

    public static string HistoryTableName => EfMigrationsHistory.TableName(HistoryModuleName);
}
