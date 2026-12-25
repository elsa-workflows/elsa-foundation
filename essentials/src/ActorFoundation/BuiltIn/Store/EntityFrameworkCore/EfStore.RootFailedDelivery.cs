using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal async Task<bool> CanRetryParkDeliveryAsync(string tenant, string reference, FoundationParkMark mark, CancellationToken token)
    {
        await using var db = create();
        await using var pin = await BeginPinnedRootOperationAsync(db, token);
        return await ParkReader.CanRetryAsync(db, tenant, reference, mark, token);
    }

    /// <summary>The waits of <paramref name="references"/> that an operator resumed without this event, so that it does not reach them again.</summary>
    internal static async Task<HashSet<(string Reference, string Wait)>> ReadSkippedParkEventWaitsAsync(KernelDb db, string key, string eventId,
        string[] references, CancellationToken token)
    {
        if (references.Length == 0) return [];
        var digest = FoundationRootCreator.OperationDigest(eventId);
        await using var engine = EngineDialect.For(db).Open(db);
        var rows = await engine.Set<ParkSkippedEventEntity>()
            .Where(row => references.Contains(row.Reference) && row.Key == key && row.Event == digest)
            .Select(row => new { row.Reference, row.Wait }).ToListAsync(token);
        return rows.Select(row => (row.Reference, row.Wait)).ToHashSet();
    }
}
