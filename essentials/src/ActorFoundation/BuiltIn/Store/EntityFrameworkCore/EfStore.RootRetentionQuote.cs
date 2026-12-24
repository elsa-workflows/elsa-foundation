using Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal sealed record RetentionMillis(long? Finished, long? Cancelled, long? Faulted)
    {
        internal static RetentionMillis From(ActorRetentionWindows windows) => new(
            Milliseconds(windows.Finished), Milliseconds(windows.Cancelled), Milliseconds(windows.Faulted));

        private static long? Milliseconds(TimeSpan? window)
        {
            if (window is not { } finite) return null;
            ArgumentOutOfRangeException.ThrowIfLessThan(finite, TimeSpan.Zero, nameof(window));
            // Terminal times have millisecond resolution. Round a partial millisecond up to preserve the age boundary.
            var (whole, partial) = Math.DivRem(finite.Ticks, TimeSpan.TicksPerMillisecond);
            return whole + (partial == 0 ? 0 : 1);
        }
    }

    internal async Task<ActorRetentionQuote> ReadRootRetentionQuoteAsync(string tenant, string actorType,
        ActorRetentionWindows previous, ActorRetentionWindows proposed, KeyValuePair<string, string>? definitionLabel,
        long? asOf, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorType);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(proposed);
        if (asOf is < 0) throw new ArgumentOutOfRangeException(nameof(asOf));
        if (definitionLabel is { } label && (label.Key is null || label.Value is null))
            throw new ArgumentException("An exact label requires its key and value.", nameof(definitionLabel));
        var before = RetentionMillis.From(previous);
        var after = RetentionMillis.From(proposed);
        var type = DurableKeyJson.Write(actorType);
        var encodedLabel = definitionLabel is { } exact ? DurableKeyJson.Write(exact) : null;
        await using var db = create();
        if (Engine is not null || !db.UsesRootTerminalSelection || !db.UsesRootParkInspection)
            throw new NotSupportedException("Retention planning requires a qualified terminal and Park projection.");
        if (db.UsesSqliteRootRuntime)
            return await RetentionStatements.For(db).ReadQuoteAsync(db, tenant, type, encodedLabel, before, after, asOf, token);
        if (!postgres) throw new NotSupportedException("Retention planning requires the PostgreSQL or SQLite root actor projection.");
        return await RetentionStatements.For(db).ReadQuoteAsync(db, tenant, type, encodedLabel, before, after, asOf, token);
    }

    internal static long CheckQuoteClock(long? asOf, long providerNow)
    {
        if (asOf > providerNow) throw new ArgumentOutOfRangeException(nameof(asOf), "The retention quote cannot use a future clock.");
        return asOf ?? providerNow;
    }

}
