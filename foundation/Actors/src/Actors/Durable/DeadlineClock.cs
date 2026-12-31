namespace Elsa.Actors.Durable;

/// <summary>
/// The time of the database, for one question: has this deadline passed? It costs no query when a reading of less than a second ago
/// already shows that the deadline is still to come.
/// </summary>
/// <param name="read">Reads the time of the database, in Unix milliseconds.</param>
/// <param name="host">Measures how long ago that was.</param>
internal sealed class DeadlineClock(Func<CancellationToken, ValueTask<long>> read, TimeProvider host)
{
    private static readonly TimeSpan Freshness = TimeSpan.FromSeconds(1);

    private Reading? _last;

    /// <summary>The time of the database. When it was not read for this call, all of it is before <paramref name="deadline"/>.</summary>
    internal async ValueTask<DatabaseTime> ReadAsync(long deadline, CancellationToken token)
    {
        if (Volatile.Read(ref _last) is { } last && host.GetElapsedTime(last.Started) is var sinceStart && sinceStart < Freshness)
        {
            // The database read its clock at some moment between the start and the end of the query.
            var latest = last.Time + (long)Math.Ceiling(sinceStart.TotalMilliseconds);
            if (latest < deadline) return new(last.Time + (long)host.GetElapsedTime(last.Ended).TotalMilliseconds, latest);
        }

        var started = host.GetTimestamp();
        var time = await read(token);
        Volatile.Write(ref _last, new(time, started, host.GetTimestamp()));
        return new(time, time);
    }

    private sealed record Reading(long Time, long Started, long Ended);
}

/// <summary>The time of the database, in Unix milliseconds, as exactly as this host knows it.</summary>
/// <param name="Earliest">For how long to wait: from here on a wait never ends before its deadline.</param>
/// <param name="Latest">For whether a deadline has passed.</param>
internal readonly record struct DatabaseTime(long Earliest, long Latest);
