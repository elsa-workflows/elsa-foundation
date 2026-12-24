using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal const string ParkTerminating = "terminating";
    internal const string ParkDeleting = "deleting";

    internal static string ParkResolutionSql(string row) => $"""
        CASE {row}."FoundationParkClearingKind" WHEN '{Kinds.Terminate}' THEN '{ParkTerminating}' WHEN '{Kinds.Delete}' THEN '{ParkDeleting}' END
        """;

    internal static string? ParkResolutionFor(string? kind) => kind switch
    {
        Kinds.Terminate => ParkTerminating,
        Kinds.Delete => ParkDeleting,
        null => null,
        _ => throw RootShape()
    };
}
