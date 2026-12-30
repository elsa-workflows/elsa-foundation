using Microsoft.EntityFrameworkCore;

namespace Elsa.Persistence.EntityFrameworkCore;

/// <summary>
/// The database's own UTC clock, so that all hosts measure leases and waits with one clock. Every read gives the time of
/// that statement, also inside a transaction that waited for a lock.
/// </summary>
public static class EfDatabaseClock
{
    public static async Task<DateTimeOffset> NowAsync(DbContext context, CancellationToken cancellationToken)
    {
        var sql = context.Database.ProviderName switch
        {
            // SQLite freezes now only within one statement; integer seconds plus milliseconds avoid float tick loss.
            EfProviderNames.Sqlite => "SELECT 621355968000000000 + CAST(strftime('%s', 'now') AS INTEGER) * 10000000 " +
                                      "+ CAST(substr(strftime('%f', 'now'), 4, 3) AS INTEGER) * 10000 AS Value /* elsa.utc-clock */",
            EfProviderNames.SqlServer => "SELECT DATEDIFF_BIG(MICROSECOND, CONVERT(datetime2(7), '0001-01-01T00:00:00.0000000'), " +
                                         "SYSUTCDATETIME()) * 10 AS Value /* elsa.utc-clock */",
            // now() would be the start of the transaction, before any wait for a lock.
            EfProviderNames.PostgreSql => "SELECT (TRUNC(EXTRACT(EPOCH FROM clock_timestamp()) * 10000000)::bigint + 621355968000000000) " +
                                          "AS \"Value\" /* elsa.utc-clock */",
            EfProviderNames.MySql => "SELECT CAST(621355968000000000 + TIMESTAMPDIFF(MICROSECOND, " +
                                     "CAST('1970-01-01 00:00:00.000000' AS DATETIME(6)), UTC_TIMESTAMP(6)) * 10 AS SIGNED) AS Value /* elsa.utc-clock */",
            var provider => throw new NotSupportedException($"No database clock is known for provider '{provider}'.")
        };
        var ticks = await context.Database.SqlQueryRaw<long>(sql).SingleAsync(cancellationToken);
        return new DateTimeOffset(ticks, TimeSpan.Zero);
    }
}
