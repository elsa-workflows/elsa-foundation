using System.Text;

namespace Kernel.EntityFramework;

internal static partial class RootPublicEventStarts
{
    internal sealed record MatchPage(string? Through, bool Complete);

    internal static async Task<bool> HasMatchesAsync(KernelDb db, string tenant, string key, CancellationToken token)
    {
        RequireTransaction(db);
        return await RootPublicEventHost.ReadAsync(db, token) is not { ProtectsStarts: true } &&
            await EventStartStatements.For(db).HasMatchAsync(db, tenant, key, token);
    }

    internal static async Task<MatchPage> MatchPageAsync(KernelDb db, RootPublicEventDispatch.Publication publication, CancellationToken token)
    {
        RequireTransaction(db);
        var after = publication.Position.StartThrough;
        if (await RootPublicEventHost.ReadAsync(db, token) is { ProtectsStarts: true }) return new(after, Complete: true);
        var statements = EventStartStatements.For(db);
        var candidates = await statements.ReadMatchPageAsync(db, publication.Tenant, publication.Key, after, token);
        if (candidates.Count == 0) return new(after, Complete: true);

        var (text, _) = publication.Payload;
        var payloadBytes = text is null ? 0 : Encoding.UTF8.GetByteCount(text);
        var waits = new List<string>(candidates.Count);
        var registrations = new List<string>(candidates.Count);
        var bytes = 0L;
        foreach (var candidate in candidates)
        {
            // The capture stores the template and payload, and dispatch writes them again in the creator/Event pair.
            var size = 2 * (candidate.TemplateBytes + payloadBytes) + Encoding.UTF8.GetByteCount(candidate.Wait) + 1024;
            if (waits.Count > 0 && bytes + size > ParkRecoveryCredit.LimitBytes) break;
            waits.Add(candidate.Wait);
            registrations.Add(candidate.Registration);
            bytes += size;
        }

        await statements.CaptureSelectedAsync(db, publication, waits, token);
        await DispatchAsync(db, publication.Tenant, publication.Occurrence, publication.KeepUntil, token,
            rememberDelivery: true, selectedRegistrations: registrations);
        return new(waits[^1], waits.Count == candidates.Count && candidates.Count < InMemoryStore.ParkPageLimit);
    }
}
