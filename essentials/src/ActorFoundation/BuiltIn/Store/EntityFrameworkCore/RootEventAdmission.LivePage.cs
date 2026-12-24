using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal static partial class RootEventAdmission
{
    internal sealed record LiveMatchPage(SubscriptionPosition? Through, bool Complete);

    internal static async Task<LiveMatchPage> MatchLivePageAsync(KernelDb db, string tenant, string key, string eventId,
        string occurrence, (string? Text, bool Escaped) payload, long keepUntil, SubscriptionPosition? after,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null)
            throw new StoreFormatException("A publication page requires an open owned transaction.");
        var statements = LiveEventStatements.For(db);
        FormattableString BindLive(FormattableString sql) => BindEventSource(sql, bind);
        var waitPage = await ReadLiveMatchPageAsync(db, statements, tenant, key, after, BindLive, token);
        if (waitPage is [{ Instance: null }]) return new(after, Complete: true);

        var skipped = await EfStore.ReadSkippedParkEventWaitsAsync(db, key, eventId,
            waitPage.Select(wait => wait.Reference!).Distinct(StringComparer.Ordinal).ToArray(), token);
        var pending = new List<MessageEntity>(waitPage.Count);
        var examined = 0;
        var through = after;
        var bytes = 0L;
        var bodyBytes = payload.Text is { } body ? Encoding.UTF8.GetByteCount(body) : 0;
        foreach (var wait in waitPage)
        {
            if (skipped.Contains((wait.Reference!, wait.Wait!)))
            {
                through = new(wait.Instance!, wait.Wait!);
                examined++;
                continue;
            }

            var (header, stored, kind) = EncodeDirect(eventId, 1, Kinds.Event, payload, null, held: false,
                new(key, wait.Wait!), eventOccurrence: occurrence);
            var wireBytes = (long)bodyBytes + Encoding.UTF8.GetByteCount(header);
            if (!FoundationMetadataLimits.FitsLiveWaitName(wait.Wait!) || wireBytes > EfStore.RootContentBytes)
                throw new StoreFormatException("A publication has a wait outside the committed Event envelope.");
            var id = PublicEventOccurrence(wait.Reference!, occurrence, eventId, wait.Wait!);
            var size = wireBytes + Encoding.UTF8.GetByteCount(id) + Encoding.UTF8.GetByteCount(wait.Instance!);
            if (pending.Count > 0 && bytes + size > ParkRecoveryCredit.LimitBytes) break;
            pending.Add(new MessageEntity
            {
                Id = id, InboxScope = InboxKey.FoundationOccurrenceScope, Target = wait.Instance!, Partition = wait.Partition!.Value,
                Kind = kind, Start = header, Payload = stored
            });
            bytes += size;
            examined++;
            through = new(wait.Instance!, wait.Wait!);
        }

        var deliveries = await RootPublicEventLiveWaits.ClaimPublishedAsync(db, occurrence,
            pending.Select(message => message.Id).ToArray(), bind, token);
        pending.RemoveAll(message => !deliveries.Contains(message.Id));
        if (pending.Count != 0) await statements.EnqueueAsync(db, pending, keepUntil, BindLive, "/*event-source*/", token);
        return new(through, examined == waitPage.Count && waitPage.Count < InMemoryStore.ParkPageLimit);
    }

    private static async Task<List<LiveEventStatements.LiveMatch>> ReadLiveMatchPageAsync(KernelDb db,
        LiveEventStatements statements, string tenant, string key, SubscriptionPosition? after,
        Func<FormattableString, FormattableString> bind, CancellationToken token)
    {
        var matches = await statements.ReadLiveMatchPageAsync(db, tenant, key, after, bind, token);
        RequireSource(matches[0].SourceReady);
        return matches;
    }
}
