using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal static class RootPublicEventDispatch
{
    internal const string Table = "FoundationPublicEventDispatch";

    internal static string Columns(bool sqlite)
    {
        var text = sqlite ? "TEXT COLLATE BINARY" : """text COLLATE "C" """;
        var boolean = sqlite ? "INTEGER" : "boolean";
        return $"""
            "Occurrence" {text} NOT NULL PRIMARY KEY REFERENCES "FoundationPublicEventPublications" ("Occurrence") ON DELETE CASCADE,
            "Ticket" {text} NOT NULL UNIQUE, "Target" {text} NOT NULL, "Partition" integer NOT NULL CHECK ("Partition" >= 0),
            "Status" integer NOT NULL CHECK ("Status" IN (0, 1, 2)),
            "LiveThroughInstance" {text}, "LiveThroughWait" {text}, "LiveComplete" {boolean} NOT NULL,
            "StartThrough" {text}, "StartsComplete" {boolean} NOT NULL,
            CHECK (("LiveThroughInstance" IS NULL) = ("LiveThroughWait" IS NULL)),
            CHECK ("LiveComplete" OR ("StartThrough" IS NULL AND NOT "StartsComplete"))
            """;
    }

    internal sealed record Cursor(SubscriptionPosition? LiveThrough, bool LiveComplete, string? StartThrough,
        bool StartsComplete = false)
    {
        internal static Cursor Initial { get; } = new(null, false, null);
    }

    internal sealed record Publication(string Occurrence, string Tenant, string Key, string EventId,
        (string? Text, bool Escaped) Payload, long KeepUntil, Cursor Position);

    internal static async Task AddAsync(KernelDb db, string occurrence, string ticket, string target, int partition,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var inserted = await EventDispatchStatements.For(db).InsertDispatchAsync(db, occurrence, ticket, target, partition, bind, token);
        if (inserted != 1) throw SourceChanged();
    }

    internal static async Task<Publication?> ReadPendingAsync(KernelDb db, string occurrence, string ticket, string target, int partition,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var row = await EventDispatchStatements.For(db).ReadDispatchAsync(db, occurrence, ticket, target, partition, bind, token);
        if (!row.SourceReady) throw SourceChanged();
        if (row.Tenant is null) return null;
        if (row.KeepUntil is not { } keepUntil || row.PayloadEscaped is not { } escaped || row.LiveComplete is not { } liveComplete ||
            row.StartsComplete is not { } startsComplete)
            throw new StoreFormatException("The pending publication is missing its payload retention or cursor state.");
        SubscriptionPosition? through = row.LiveThroughInstance is { } instance ? new(instance, row.LiveThroughWait!) : null;
        return new(occurrence, row.Tenant, row.Key!, DurableKeyJson.Read<string>(row.EventId!), (row.Payload, escaped), keepUntil,
            new(through, liveComplete, row.StartThrough, startsComplete));
    }

    internal static async Task<bool> ChangeAsync(KernelDb db, Publication publication, Cursor next, Contract.PublicationStatus status,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var before = publication.Position;
        var changed = await EventDispatchStatements.For(db).AdvanceDispatchAsync(db, publication.Occurrence, before, next, (int)status, bind,
            token);
        return changed == 1;
    }

    private static StoreFormatException SourceChanged() => new("The pinned public Event dispatch source changed.");
}
