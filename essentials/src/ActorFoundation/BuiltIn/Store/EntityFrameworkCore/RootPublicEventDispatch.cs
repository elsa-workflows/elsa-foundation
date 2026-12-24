using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal static class RootPublicEventDispatch
{
    internal sealed record Cursor(SubscriptionPosition? LiveThrough, bool LiveComplete, string? StartThrough,
        bool StartsComplete = false)
    {
        internal static Cursor Initial { get; } = new(null, false, null);
    }

    internal sealed record Publication(string Occurrence, string Tenant, string Key, string EventId,
        (string? Text, bool Escaped) Payload, long KeepUntil, Cursor Position);

    internal static async Task AddAsync(KernelDb db, string occurrence, string ticket, string target, int partition, CancellationToken token)
    {
        var inserted = await EventDispatchStatements.For(db).InsertDispatchAsync(db, occurrence, ticket, target, partition, token);
        if (inserted != 1) throw NotStored();
    }

    internal static async Task<Publication?> ReadPendingAsync(KernelDb db, string occurrence, string ticket, string target, int partition, CancellationToken token)
    {
        var row = await EventDispatchStatements.For(db).ReadDispatchAsync(db, occurrence, ticket, target, partition, token);
        if (row is null) return null;
        if (row.KeepUntil is not { } keepUntil)
            throw new StoreFormatException("The pending publication is missing its payload retention.");
        SubscriptionPosition? through = row.LiveThroughInstance is { } instance ? new(instance, row.LiveThroughWait!) : null;
        return new(occurrence, row.Tenant, row.Key, DurableKeyJson.Read<string>(row.EventId), (row.Payload, row.PayloadEscaped), keepUntil,
            new(through, row.LiveComplete, row.StartThrough, row.StartsComplete));
    }

    internal static async Task<bool> ChangeAsync(KernelDb db, Publication publication, Cursor next, Contract.PublicationStatus status, CancellationToken token)
    {
        var before = publication.Position;
        var changed = await EventDispatchStatements.For(db).AdvanceDispatchAsync(db, publication.Occurrence, before, next, (int)status,
            token);
        return changed == 1;
    }

    private static StoreFormatException NotStored() => new("The public Event dispatch was not stored.");
}
