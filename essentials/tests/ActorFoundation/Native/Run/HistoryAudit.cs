using Kernel.EntityFramework;
using Kernel.Foundation.Postgres;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

// history-audit (#6350): re-derives the sequenced journal ranges, Playback rows, invalid marks and scope memberships of a
// shipped store's journal rows in a window of positions with the projection's own SQL, and lists every row that differs.
// Exit code 0 when none differs, 1 otherwise.
internal static class HistoryAudit
{
    internal static async Task<int> RunAsync(bool postgres, string store, string[] window)
    {
        var from = window.Length > 0 ? long.Parse(window[0], System.Globalization.CultureInfo.InvariantCulture) : 0;
        var to = window.Length > 1 ? long.Parse(window[1], System.Globalization.CultureInfo.InvariantCulture) : long.MaxValue;
        if (from > to)
        {
            Console.Error.WriteLine("history-audit: the window's first position is after its last.");
            return 2;
        }
        var options = postgres
            ? new DbContextOptionsBuilder<KernelDb>().UseNpgsql(store).Options
            : new DbContextOptionsBuilder<KernelDb>().UseSqlite(new SqliteConnectionStringBuilder
                { DataSource = store, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ConnectionString).Options;
        await using var db = postgres ? PostgresPreviewHosting.CreateShippedContext(options) : KernelDb.ForSqliteRootShipped(options);
        var mismatches = await EfStore.AuditRootHistoryAsync(db, from, to, CancellationToken.None);
        foreach (var mismatch in mismatches)
            Console.WriteLine($"differs {mismatch.Part} partition {mismatch.Partition} position {mismatch.Position} actor {mismatch.Actor}");
        Console.WriteLine(mismatches.Count == 0 ? $"ok history audit of positions {from}..{to}: no differences"
            : $"history audit of positions {from}..{to}: {mismatches.Count} differences");
        return mismatches.Count == 0 ? 0 : 1;
    }
}
