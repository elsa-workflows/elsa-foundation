using System.Text.Json;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

/// <summary>
/// The published workflows that events start, and the starts that events caused. A start remembers what it needs from its registration, so
/// removing the registration leaves it as it is.
/// </summary>
internal static partial class RootEventStarts
{
    private const string OutsideEventIdPrefix = "~protected-public/1:";
    internal const long ReplayWindowMilliseconds = 60 * 60 * 1000;
    internal const int PageSize = 64;

    private sealed record RegistrationRow(int Ordinal, string Node, string Key, string Authority);

    /// <summary>Replaces the event keys that start a slot, unless the slot already has this revision or a later one.</summary>
    internal static async Task<EventRegistrationResult> ApplyAsync(KernelDb db, string tenant, string slot, long revision,
        IReadOnlyList<EventStartRegistration> registrations, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(revision);
        var rows = EventStartRegistration.Encode(slot, registrations)
            .Select((item, ordinal) => new RegistrationRow(ordinal, item.Registration.Node, Qualify(tenant, item.Registration.Key), item.Authority)).ToArray();
        var fingerprint = FoundationRootCreator.OperationDigest(JsonSerializer.Serialize(rows));

        var dialect = EngineDialect.For(db);
        await using var engine = dialect.Open(db);
        // The slot goes first, so that nobody replaces its keys before they are locked. A publisher locks the same keys.
        await dialect.LockKeysAsync(db, [$"event-start-slot:{tenant}_{slot}"], token);
        var stored = await engine.Set<EventStartSlotEntity>().SingleOrDefaultAsync(row => row.Tenant == tenant && row.Slot == slot, token);
        if (revision < stored?.Revision) return EventRegistrationResult.Stale;
        if (revision == stored?.Revision)
            return stored.Fingerprint == fingerprint ? EventRegistrationResult.Duplicate : EventRegistrationResult.Conflict;

        var replaced = engine.Set<EventStartRegistrationEntity>().Where(row => row.Tenant == tenant && row.Slot == slot);
        var keys = await replaced.Select(row => row.Key).Distinct().ToListAsync(token);
        await dialect.LockKeysAsync(db, [.. keys.Union(rows.Select(row => row.Key))], token);
        stored ??= engine.Add(new EventStartSlotEntity { Tenant = tenant, Slot = slot }).Entity;
        (stored.Revision, stored.Fingerprint) = (revision, fingerprint);
        await replaced.ExecuteDeleteAsync(token);
        engine.AddRange(rows.Select(row => new EventStartRegistrationEntity
            { Tenant = tenant, Slot = slot, Ordinal = row.Ordinal, Node = row.Node, Key = row.Key, Authority = row.Authority }));
        await engine.SaveChangesAsync(token);
        return EventRegistrationResult.Applied;
    }

    // The cursor belongs to one scan. A new sweep must restart from null so a later publication behind it is found.
    internal static async Task<IReadOnlyList<EventStartTarget>> ListAsync(KernelDb db, string tenant, string? after, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        var from = after ?? "";
        var rows = await ReadPageAsync(Pending(engine, tenant).Where(row => string.Compare(row.Id, from) > 0).OrderBy(row => row.Id), PageSize, token);
        return rows.ConvertAll(row => Project(tenant, row));
    }

    /// <summary>The last start that is pending now.</summary>
    internal static async Task<long> ReadPendingTailAsync(KernelDb db, string tenant, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await Pending(engine, tenant).MaxAsync(row => (long?)row.Ordinal, token) ?? 0;
    }

    /// <summary>The pending starts after <paramref name="after"/> up to <paramref name="through"/>, in the order in which events caused them.</summary>
    internal static async Task<IReadOnlyList<EventStartScanItem>> ReadPendingPageAsync(KernelDb db, string tenant,
        long after, long through, int limit, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(after);
        ArgumentOutOfRangeException.ThrowIfLessThan(through, after);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, PageSize);
        await using var engine = EngineDialect.For(db).Open(db);
        var rows = await ReadPageAsync(Pending(engine, tenant).Where(row => row.Ordinal > after && row.Ordinal <= through).OrderBy(row => row.Ordinal),
            limit, token);
        return rows.ConvertAll(row => new EventStartScanItem(row.Ordinal, Project(tenant, row)));
    }

    internal static async Task<(EventStartTarget? Pending, string? Settled)> ReadWorkAsync(KernelDb db, string tenant, string target, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        var row = await engine.Set<EventStartTargetEntity>().AsNoTracking().SingleOrDefaultAsync(row => row.Tenant == tenant && row.Id == target, token)
            ?? throw Refused();
        if (row.Reference is null) return (Project(tenant, row), null);
        return await HasBirthAsync(engine, row, token) ? (null, row.Reference) : throw RowsChanged();
    }

    private static IQueryable<EventStartTargetEntity> Pending(ActorFoundationDbContext engine, string tenant) =>
        engine.Set<EventStartTargetEntity>().AsNoTracking().Where(row => row.Tenant == tenant && row.Reference == null);

    private static async Task<List<EventStartTargetEntity>> ReadPageAsync(IQueryable<EventStartTargetEntity> ordered, int limit, CancellationToken token) =>
        (await BoundedPage.ReadAsync(ordered.Select(row => new SizedRow<EventStartTargetEntity>
        {
            Row = row, Bytes = (long)ActorFoundationDbContext.ByteCount(row.Authority!) + ActorFoundationDbContext.ByteCount(row.Payload ?? "")
        }), limit, FoundationMetadataLimits.MessageContentBytes, token)).Rows;

    /// <summary>Whether the workflow that a settled start names was born with it. Unlike the receipt of an ordinary start, that never expires.</summary>
    private static Task<bool> HasBirthAsync(ActorFoundationDbContext engine, EventStartTargetEntity row, CancellationToken token) =>
        engine.Set<RootBirthEntity>().AnyAsync(birth => birth.Tenant == row.Tenant && birth.Reference == row.Reference &&
            birth.Fingerprint == row.BirthFingerprint && birth.Creation == 1, token);

    private static EventStartTarget Project(string tenant, EventStartTargetEntity row)
    {
        var authority = ReadRegistration(row.Authority!);
        var storedEventId = row.EventId;
        if (Qualify(tenant, authority.Key) != row.Key || row.Id != TargetId(tenant, storedEventId, row.Slot, authority.Node))
            throw RowsChanged();
        var eventId = storedEventId;
        if (storedEventId.StartsWith(OutsideEventIdPrefix, StringComparison.Ordinal))
        {
            string[] identity;
            try { identity = DurableKeyJson.Read<string[]>(storedEventId[OutsideEventIdPrefix.Length..]); }
            catch (JsonException) { throw RowsChanged(); }
            if (identity is not [{ } occurrence, { Length: > 0 } publicId] ||
                !FoundationRootCreator.IsGeneratedReference(occurrence) ||
                publicId.StartsWith('~') || !FoundationMetadataLimits.FitsName(publicId))
                throw RowsChanged();
            eventId = publicId;
        }
        return new(tenant, row.Id, row.Slot, row.Revision, eventId, authority.Key,
            row.Payload is { } body ? DurableKeyJson.Read<string>(body) : null, authority);
    }

    /// <summary>
    /// The workflow that this start created already, or null when it may create one now: only as its registration said when the event arrived.
    /// </summary>
    /// <param name="settling">Whether the caller creates the workflow in this transaction. Nobody else then settles the start meanwhile.</param>
    internal static async Task<string?> CheckTargetAsync(KernelDb db, string tenant, string id, StartSpec spec, bool settling, CancellationToken token)
    {
        var dialect = EngineDialect.For(db);
        await using var engine = dialect.Open(db);
        var targets = settling
            ? dialect.Hold<EventStartTargetEntity>(engine, "\"Tenant\" = {0} AND \"Id\" = {1}", tenant, id)
            : engine.Set<EventStartTargetEntity>().Where(row => row.Tenant == tenant && row.Id == id);
        var target = await targets.AsNoTracking().SingleOrDefaultAsync(token) ?? throw Refused();
        if (target.Reference is { } reference)
        {
            if (!await HasBirthAsync(engine, target, token)) throw RowsChanged();
            return target.Intent == Intent(spec) ? reference : throw Refused();
        }
        var registration = ReadRegistration(target.Authority!);
        if (registration.Template.Type != spec.Model || registration.Template.TypeData != spec.Definition ||
            (History)registration.Template.History != spec.History || spec.Ephemeral) throw Refused();
        return null;
    }

    /// <summary>Records the workflow that a start created. The start stays a while, to give a repeated attempt the same answer.</summary>
    internal static async Task SettleAsync(KernelDb db, string tenant, string id, StartSpec spec, PreparedRootStart stage, CancellationToken token)
    {
        var dialect = EngineDialect.For(db);
        await using var engine = dialect.Open(db);
        var (until, intent) = (checked(await dialect.ReadTimeAsync(db, token) + ReplayWindowMilliseconds), Intent(spec));
        if (await engine.Set<EventStartTargetEntity>().Where(row => row.Tenant == tenant && row.Id == id && row.Reference == null)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Reference, stage.Reference).SetProperty(row => row.Intent, intent)
                    .SetProperty(row => row.BirthFingerprint, stage.Fingerprint).SetProperty(row => row.Authority, (string?)null)
                    .SetProperty(row => row.Payload, (string?)null).SetProperty(row => row.ReceiptUntil, row => row.ReceiptUntil > until ? row.ReceiptUntil : until),
                    token) != 1)
            throw RowsChanged();
    }

    /// <summary>Removes a start that may not create its workflow.</summary>
    internal static async Task DropAsync(KernelDb db, string tenant, string id, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        await engine.Set<EventStartTargetEntity>().Where(row => row.Tenant == tenant && row.Id == id && row.Reference == null).ExecuteDeleteAsync(token);
    }

    // The id of a start comes from its event, and an event is delivered once. So a deleted start cannot come back, and an attempt on it is refused.
    internal static async Task<int> PruneSettledAsync(KernelDb db, string tenant, CancellationToken token)
    {
        var dialect = EngineDialect.For(db);
        await using var engine = dialect.Open(db);
        var now = await dialect.ReadTimeAsync(db, token);
        var expired = await engine.Set<EventStartTargetEntity>().Where(row => row.Tenant == tenant && row.Reference != null && row.ReceiptUntil < now)
            .OrderBy(row => row.ReceiptUntil).ThenBy(row => row.Id).Take(PageSize).Select(row => row.Ordinal).ToArrayAsync(token);
        return expired.Length == 0 ? 0
            : await engine.Set<EventStartTargetEntity>().Where(row => expired.Contains(row.Ordinal)).ExecuteDeleteAsync(token);
    }

    /// <summary>Whether a revision that the slot has moved past has no start left to make.</summary>
    internal static async Task<bool> ConfirmDrainedAsync(KernelDb db, string tenant, string slot, long revision, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        var (pending, staged) = (Pending(engine, tenant), engine.Set<PagedEventStartEntity>());
        return await engine.Set<EventStartSlotEntity>().AnyAsync(row => row.Tenant == tenant && row.Slot == slot && row.Revision > revision &&
            !pending.Any(start => start.Slot == slot && start.Revision == revision) &&
            !staged.Any(start => start.Tenant == tenant && start.Slot == slot && start.Revision == revision), token);
    }

    private static string TargetId(string tenant, string publication, string slot, string node) =>
        FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new { tenant, publication, slot, node }));
    private static string Intent(StartSpec spec) => FoundationRootCreator.OperationDigest(DurableKeyJson.Write(spec));
    private static string Qualify(string tenant, string key) => tenant + "_" + key;
    private static RootAdmissionRefused Refused() => new(Contract.RefusalReason.TargetMismatch, TimeSpan.Zero);
    private static StoreFormatException RowsChanged() => new("The selected event start rows changed or are incomplete.");

    private static EventStartRegistration ReadRegistration(string authority)
    {
        var registration = DurableKeyJson.Read<EventStartRegistration>(authority);
        registration.Validate();
        return registration;
    }
}
