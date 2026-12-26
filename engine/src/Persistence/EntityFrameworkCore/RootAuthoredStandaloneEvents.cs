using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// The events that workflows of one tenant publish, for the host to hand on to another system. Each stays until the host confirms that it did.
/// </summary>
internal static class RootAuthoredStandaloneEvents
{
    private const int PageSize = 32;

    // What an event takes besides its payload, at most.
    private const int EventOverheadBytes = 2048;

    internal static async Task InstallAsync(KernelDb db, bool create, CancellationToken token)
    {
        if (create)
        {
            await using var engine = EngineDialect.For(db).Open(db);
            engine.Add(new AuthoredEventHostEntity { Singleton = true, Tenant = db.PublicEventHost?.AuthoredStandaloneTenant });
            await engine.SaveChangesAsync(token);
        }
        await ReadTenantAsync(db, token);
    }

    /// <summary>The tenant whose events are handed on, or null when none are. It stays so until the transaction ends.</summary>
    internal static async Task<string?> ReadTenantAsync(KernelDb db, CancellationToken token)
    {
        var dialect = EngineDialect.For(db);
        await using var engine = dialect.Open(db);
        var selected = await dialect.HoldShared<AuthoredEventHostEntity>(engine, "\"Singleton\" = {0}", true).AsNoTracking().SingleOrDefaultAsync(token);
        if (selected is null || selected.Tenant is { } tenant && !IsOrdinaryTenant(tenant) || selected.Tenant != db.PublicEventHost?.AuthoredStandaloneTenant)
            throw new StoreFormatException("The selected authored standalone Event publisher scope does not belong to the installed store.");
        return selected.Tenant;
    }

    private static bool IsOrdinaryTenant(string tenant) => tenant.Length is >= 1 and <= 64 &&
        tenant.All(value => value is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');

    /// <summary>Adds an event that <paramref name="publisher"/> published, for the host to hand on. The caller saves it.</summary>
    internal static void Capture(ActorFoundationDbContext engine, EfStore.WorkerRoot publisher, RootPublicEventTicket ticket)
    {
        var name = ticket.QualifiedKey[(publisher.Tenant.Length + 1)..];
        var committed = ticket.Author!.AcceptedAt!.Value;
        var (payload, escaped) = ticket.Payload;
        engine.Add(new AuthoredEventTransferEntity
        {
            Occurrence = ticket.Occurrence, Publisher = publisher.Reference, Partition = publisher.Partition, EventName = name, Payload = payload,
            PayloadEscaped = escaped, CommittedAt = committed,
            Fingerprint = Fingerprint(publisher.Tenant, ticket.Occurrence, publisher.Reference, publisher.Partition, name, payload, escaped, committed)
        });
    }

    internal static async Task<IReadOnlyList<AuthoredStandaloneEvent>> ReadAsync(KernelDb db, Contract.BoundScope scope,
        AuthoredStandaloneEventCursor? after, CancellationToken token)
    {
        await RequireScopeAsync(db, scope, token);
        if (after is not null && (after.CommittedAt <= 0 || !FoundationRootCreator.IsGeneratedReference(after.Occurrence)))
            throw new ArgumentException("The standalone Event cursor is invalid.", nameof(after));
        var (time, occurrence) = (after?.CommittedAt ?? 0, after?.Occurrence ?? "");
        await using var engine = EngineDialect.For(db).Open(db);
        var pending = engine.Set<AuthoredEventTransferEntity>().AsNoTracking()
            .Where(row => row.CommittedAt >= time && (row.CommittedAt != time || string.Compare(row.Occurrence, occurrence) > 0))
            .OrderBy(row => row.CommittedAt).ThenBy(row => row.Occurrence)
            .Select(row => new SizedRow<AuthoredEventTransferEntity>
            {
                Row = row, Bytes = ActorFoundationDbContext.ByteCount(row.Payload ?? "") + (long)EventOverheadBytes
            });
        var page = await BoundedPage.ReadAsync(pending, PageSize, FoundationMetadataLimits.MessageContentBytes, token);
        return page.Rows.Select(row =>
        {
            if (row.Fingerprint != Fingerprint(scope.Tenant, row.Occurrence, row.Publisher, row.Partition, row.EventName,
                    row.Payload, row.PayloadEscaped, row.CommittedAt))
                throw new InvalidDataException("The pending standalone Event does not match its captured publication.");
            return new AuthoredStandaloneEvent(row.Occurrence, new(row.Publisher), row.EventName,
                RootAdmissionWire.DecodePayload(row.Payload, row.PayloadEscaped), row.CommittedAt, row.Fingerprint);
        }).ToArray();
    }

    internal static async Task<bool> AcknowledgeAsync(KernelDb db, Contract.BoundScope scope, string occurrence, string fingerprint, CancellationToken token)
    {
        await RequireScopeAsync(db, scope, token);
        if (!FoundationRootCreator.IsGeneratedReference(occurrence) || !FoundationRootCreator.IsGeneratedReference(fingerprint))
            throw new ArgumentException("The standalone Event acknowledgement is invalid.");
        await using var engine = EngineDialect.For(db).Open(db);
        return await engine.Set<AuthoredEventTransferEntity>().Where(row => row.Occurrence == occurrence && row.Fingerprint == fingerprint)
            .ExecuteDeleteAsync(token) == 1;
    }

    private static async Task RequireScopeAsync(KernelDb db, Contract.BoundScope scope, CancellationToken token)
    {
        if (scope.IsHostIsolated || await ReadTenantAsync(db, token) != scope.Tenant)
            throw new NotSupportedException("This actor scope cannot transfer authored standalone Events.");
    }

    private static string Fingerprint(string tenant, string occurrence, string publisher, int partition, string name,
        string? payload, bool escaped, long committedAt) => FoundationRootCreator.OperationDigest(DurableKeyJson.Write(
            new { Kind = "standalone-event-transfer/1", tenant, occurrence, publisher, partition, name, payload, escaped, committedAt }));
}
