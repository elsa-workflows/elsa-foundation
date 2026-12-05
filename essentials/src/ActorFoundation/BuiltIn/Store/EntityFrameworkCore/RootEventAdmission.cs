using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.RootAdmissionWire;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal static partial class RootEventAdmission
{
    internal static bool IsValid(HeldRootRequest request, string key, string? payload) =>
        request.IsOpen && FoundationMetadataLimits.IsOutsideMessageId(request.Caller.Id) &&
        FoundationMetadataLimits.FitsLiveWaitName(key) && FoundationMetadataLimits.FitsContent(payload, FoundationMetadataLimits.EventContentBytes);

    // All registrations and publications of a qualified key enter the same transaction order. The sorted lock IDs
    // also give a multi-wait checkpoint one acquisition order even if two keys share a hash.
    internal static Task LockPostgresKeysAsync(KernelDb db, string[] keys, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(ordered.lock_id)
            FROM (SELECT DISTINCT pg_catalog.hashtextextended(key COLLATE "C", 625728219) AS lock_id
                FROM unnest({keys}::text[]) AS waits(key)) ordered
            ORDER BY ordered.lock_id
            """, token);

    internal static Task<long> ReadPostgresClockAsync(KernelDb db, CancellationToken token) => db.Database.SqlQueryRaw<long>("""
        SELECT floor(extract(epoch from clock_timestamp()) * 1000)::bigint AS "Value"
        """).SingleAsync(token);

    internal static async Task<HeldRootAdmission> PublishAsync(KernelDb db, HeldRootRequest request, string key,
        string? payload, long now, TimeSpan window, RootAdmissionPressure.Attempt? attempt, CancellationToken token,
        Func<FormattableString, FormattableString>? bindPostgresSource = null)
    {
        if (!db.UsesRootLiveEventWaits) throw new NotSupportedException("This root store does not serve live event requests.");
        if (request.Caller.Deadline <= now) return HeldRootAdmission.Expired;
        var qualified = request.Tenant + "_" + key;
        var id = request.Caller.Id;
        var digest = FoundationRootCreator.OperationDigest(id);
        var statements = RootLiveEventStatements.For(db);
        if ((await ReadReceiptAsync()).Duplicate) return HeldRootAdmission.Duplicate;

        var waits = await ReadWaitsAsync(db, statements, request.Tenant, qualified, BindSource, token);
        if (waits.Count == 0) return HeldRootAdmission.NoWaiter;
        if (waits.Count > FoundationMetadataLimits.MaxTurnSends) throw FanoutFull();
        var messages = new List<MessageEntity>(waits.Count);
        var address = request.Address;
        long bytes = 0;
        foreach (var wait in waits)
        {
            if (!FoundationMetadataLimits.FitsLiveWaitName(wait.Wait!)) throw new StoreFormatException("A committed event wait has an invalid identity.");
            var (header, body, kind) = EncodeDirect(id, 1, Kinds.Event, payload, null, held: true, new(qualified, wait.Wait!));
            if (!FitsEnvelope(header, body, address)) return HeldRootAdmission.Refused;
            bytes += Encoding.UTF8.GetByteCount(header) + Encoding.UTF8.GetByteCount(address) + (body is null ? 0 : Encoding.UTF8.GetByteCount(body));
            if (waits.Count > 1 && bytes > FoundationMetadataLimits.MessageContentBytes) throw FanoutFull();
            messages.Add(new MessageEntity
            {
                Id = $"{wait.Reference}/{digest}/{Guid.NewGuid():N}", InboxScope = InboxKey.FoundationOccurrenceScope,
                Target = wait.Actor!, Partition = wait.Partition!.Value, Kind = kind, Start = header, Payload = body,
                ReplyTo = address
            });
        }
        attempt?.Require(waits.Select(wait => wait.Partition!.Value).Distinct().ToArray());
        now = await statements.ReadPublishClockAsync(db, now, token);
        if (request.Caller.Deadline <= now)
        {
            attempt?.RolledBack();
            return HeldRootAdmission.Expired;
        }
        var until = checked(now + (long)window.TotalMilliseconds);

        // A held publication stores an idempotency receipt only. The payload belongs to the matches that exist now.
        var receipt = await statements.ClaimHeldReceiptAsync(db, qualified, digest, until, now, BindSource, token);
        if (receipt == 0)
        {
            _ = await ReadReceiptAsync(); // Distinguish a valid concurrent receipt from an invalid source.
            attempt?.RolledBack();
            return HeldRootAdmission.Duplicate;
        }

        await statements.EnqueueAsync(db, messages, until, BindSource, "/*event-source*/", token);
        return HeldRootAdmission.Accepted;

        FormattableString BindSource(FormattableString sql) => BindEventSource(sql, bindPostgresSource);

        async Task<RootLiveEventStatements.ReceiptState> ReadReceiptAsync()
        {
            var result = await statements.ReadHeldReceiptAsync(db, qualified, digest, now, BindSource, token);
            RequireSource(result.SourceReady);
            return result;
        }
    }

    internal static async Task PublishAuthoredAsync(KernelDb db, IReadOnlyList<EventRow> publications, long now,
        Func<FormattableString, FormattableString>? bindPostgresSource, CancellationToken token)
    {
        if (!db.UsesRootAuthoredEvents || db.Database.CurrentTransaction is null)
            throw new StoreFormatException("Authored event publication requires its fenced store format.");
        var statements = RootLiveEventStatements.For(db);
        FormattableString BindSource(FormattableString sql) => BindEventSource(sql, bindPostgresSource);

        var count = 0;
        long bytes = 0;
        foreach (var publication in publications)
        {
            var until = checked(now + publication.KeepUntil);
            var occurrence = db.UsesRootPublicEventStarts
                ? FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new[] { "authored", publication.Key, publication.Id }))
                : null;
            var waits = await ReadWaitsAsync(db, statements, publication.FoundationTenant!, publication.Key, BindSource, token);
            count += waits.Count;
            if (count > FoundationMetadataLimits.MaxTurnSends) throw AuthoredFanoutFull();
            var messages = new List<MessageEntity>(waits.Count);
            foreach (var wait in waits)
            {
                if (!FoundationMetadataLimits.FitsLiveWaitName(wait.Wait!))
                    throw new StoreFormatException("A committed event wait has an invalid identity.");
                var (header, body, kind) = EncodeDirect(publication.Id, 1, Kinds.Event, publication.Payload, null, held: false,
                    new(publication.Key, wait.Wait!), authoredEvent: occurrence is null, eventOccurrence: occurrence);
                bytes += Encoding.UTF8.GetByteCount(header) + (body is null ? 0 : Encoding.UTF8.GetByteCount(body));
                if (!FitsEnvelope(header, body) || bytes > FoundationMetadataLimits.MessageContentBytes) throw AuthoredFanoutFull();
                messages.Add(new MessageEntity
                {
                    Id = occurrence is null
                        ? AuthoredEventOccurrence(wait.Reference!, publication.Id, wait.Wait!)
                        : PublicEventOccurrence(wait.Reference!, occurrence, publication.Id, wait.Wait!),
                    InboxScope = InboxKey.FoundationOccurrenceScope,
                    Target = wait.Actor!, Partition = wait.Partition!.Value, Kind = kind, Start = header, Payload = body
                });
            }
            if (db.UsesRootEventStarts)
            {
                var captured = await RootEventStarts.CaptureAsync(db, publication, until, FoundationMetadataLimits.MaxTurnSends - count,
                    FoundationMetadataLimits.MessageContentBytes - bytes, bindPostgresSource, token);
                count += captured.Count;
                bytes += captured.Bytes;
            }
            if (occurrence is not null)
            {
                if (!FitsRetainedEventPayload(publication.Payload))
                    throw new RootPublicEventStarts.FanoutExceeded("The retained event exceeds the root delivery envelope limit.");
                var captured = await RootPublicEventStarts.CaptureAsync(db, publication.FoundationTenant!, publication.Key, publication.Id,
                    occurrence, publication.Payload, FoundationMetadataLimits.MaxTurnSends - count, FoundationMetadataLimits.MessageContentBytes - bytes,
                    bindPostgresSource, token);
                count += captured.Count;
                bytes += captured.Bytes;
                await RootPublicEventPublications.RememberAuthoredAsync(db, publication, occurrence, now, until, bindPostgresSource, token);
                if (captured.Count != 0)
                    await RootPublicEventStarts.DispatchAsync(db, publication.FoundationTenant!, occurrence, until, bindPostgresSource, token,
                        rememberDelivery: true);
                await RootPublicEventLiveWaits.RememberPublishedAsync(db, occurrence, messages.Select(message => message.Id).ToArray(),
                    bindPostgresSource, token);
            }
            var receipt = await statements.InsertAuthoredReceiptAsync(db, publication.Key, publication.Id, until, BindSource, token);
            if (receipt != 1) throw new StoreFormatException("The pinned authored event receipt could not be written.");
            if (messages.Count != 0) await statements.EnqueueAsync(db, messages, until, BindSource, "/*event-source*/", token);
        }
    }

    private static async Task<List<RootLiveEventStatements.WaitTarget>> ReadWaitsAsync(KernelDb db, RootLiveEventStatements statements,
        string tenant, string qualified, Func<FormattableString, FormattableString> bindSource, CancellationToken token)
    {
        var waits = await statements.ReadWaitsAsync(db, tenant, qualified, bindSource, token);
        RequireSource(waits[0].SourceReady);
        return waits is [{ Actor: null }] ? [] : waits;

    }

    internal static Task EnqueueRetainedLiveAsync(KernelDb db, MessageEntity message, long until,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        RootLiveEventStatements.For(db).EnqueueAsync(db, [message], until, sql => RootPublicEventStarts.Bind(sql, bind),
            RootPublicEventStarts.Source, token);

    private static StoreException AuthoredFanoutFull() =>
        new(Failure.Definite, "The authored event's live recipients exceed the atomic delivery limit.");

    private static FormattableString BindEventSource(FormattableString sql, Func<FormattableString, FormattableString>? bindPostgresSource) =>
        bindPostgresSource?.Invoke(sql) ?? FormattableStringFactory.Create(
            sql.Format.Replace("/*event-source*/", """SELECT true AS "SourceReady" """, StringComparison.Ordinal), sql.GetArguments());

    private static void RequireSource(bool sourceReady)
    {
        if (!sourceReady) throw new StoreFormatException("The pinned live event source changed during admission.");
    }

    private static RootAdmissionRefused FanoutFull() => new(Contract.RefusalReason.InboxFull, TimeSpan.FromSeconds(1));
}
