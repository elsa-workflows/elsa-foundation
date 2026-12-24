using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    // The reasons a kept Park input may carry: Consumed always, Arrived with Park arrivals.
    internal static string KeptReasons() => """ "FoundationKeptBy" IN (0, 1) """;
}
