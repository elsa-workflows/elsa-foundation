using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using System.Text;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// The starts that an event causes, from when it is accepted until the owner of its ticket made them pending. <see cref="EventStartAdmission"/> takes
/// them from there.
/// </summary>
internal static class RootEventStarts
{
    // What a start takes besides its registration, its payload and its event id.
    private const int StartOverheadBytes = 256;

    /// <summary>
    /// Adds the starts that the event of a workflow causes, unless they do not fit in the author's checkpoint. Returns how many there are and how many
    /// bytes they take.
    /// </summary>
    internal static async Task<(int Count, long Bytes)> StageMatchesAsync(EngineDbContext engine, string tenant, PublicationInfo ticket,
        int available, long availableBytes, CancellationToken token)
    {
        var matches = await MeasureMatchesAsync(engine, tenant, ticket.QualifiedKey, available, token);
        if (matches.Count > available || matches.Bytes > availableBytes)
            throw new StoreException(Failure.Definite, "The author's protected start authorities exceed the checkpoint limit.");
        if (matches.Count > 0) await StageMatchesAsync(engine, tenant, ticket.QualifiedKey, ticket.Occurrence, token);
        return matches;
    }

    /// <inheritdoc cref="IEventTransaction.MeasureEventStartsAsync"/>
    internal static async Task<(int Count, long Bytes)> MeasureMatchesAsync(EngineDbContext engine, string tenant, string key, int limit,
        CancellationToken token)
    {
        var sizes = await Matches(engine, tenant, key).Take(limit + 1).Select(row => (long)ActorMappings.ByteCount(row.Authority)).ToListAsync(token);
        return (sizes.Count, sizes.Sum());
    }

    /// <summary>
    /// Adds the starts that an event causes, as they are registered when it is accepted. The owner of its ticket makes the pending starts from them,
    /// in pages.
    /// </summary>
    internal static async Task StageMatchesAsync(EngineDbContext engine, string tenant, string key, string occurrence, CancellationToken token) =>
        engine.AddRange(await Matches(engine, tenant, key).Join(engine.Set<EventStartSlotEntity>(), row => new { row.Tenant, row.Slot },
            slot => new { slot.Tenant, slot.Slot }, (row, slot) => new PagedEventStartEntity
            {
                Occurrence = occurrence, Tenant = row.Tenant, Key = row.Key, Slot = row.Slot, Node = row.Node, Revision = slot.Revision, Authority = row.Authority
            }).ToListAsync(token));

    private static IQueryable<EventStartRegistrationEntity> Matches(EngineDbContext engine, string tenant, string key) =>
        engine.Set<EventStartRegistrationEntity>().Where(row => row.Tenant == tenant && row.Key == key);

    internal static Task<bool> HasStagedMatchesAsync(EngineDbContext engine, string occurrence, CancellationToken token) =>
        engine.Set<PagedEventStartEntity>().AnyAsync(row => row.Occurrence == occurrence, token);

    /// <summary>Makes the next pending starts of an event. Returns whether these were the last.</summary>
    internal static async Task<bool> DispatchStagedPageAsync(EngineDbContext engine, EventPublicationEntity publication, bool outside, CancellationToken token)
    {
        var eventId = EventStartRules.EventId(DurableKeyJson.Read<string>(publication.EventId), publication.Occurrence, outside);
        var payload = RootAdmissionWire.DecodePayload(publication.Payload, publication.PayloadEscaped) is { } text ? DurableKeyJson.Write(text) : null;
        long shared = Encoding.UTF8.GetByteCount(eventId) + (payload is null ? 0 : Encoding.UTF8.GetByteCount(payload)) + StartOverheadBytes;
        var (staged, complete) = await EngineDb.ReadPageAsync(engine.Set<PagedEventStartEntity>().Where(row => row.Occurrence == publication.Occurrence)
                .OrderBy(row => row.Slot).ThenBy(row => row.Node)
                .Select(row => new SizedRow<PagedEventStartEntity> { Row = row, Bytes = ActorMappings.ByteCount(row.Authority) + shared }),
            FoundationMetadataLimits.PageRows, FoundationMetadataLimits.RecoveryBytes, token);
        engine.AddRange(staged.Select(row => new EventStartTargetEntity
        {
            Tenant = row.Tenant, Id = EventStartRules.Id(row.Tenant, eventId, row.Slot, row.Node), Slot = row.Slot, Node = row.Node, Revision = row.Revision, Key = row.Key,
            EventId = eventId, Authority = row.Authority, Payload = payload, ReceiptUntil = publication.KeepUntil!.Value
        }));
        engine.RemoveRange(staged);
        return complete;
    }

    internal static Task DiscardStagedMatchesAsync(EngineDbContext engine, string occurrence, CancellationToken token) =>
        engine.Set<PagedEventStartEntity>().Where(row => row.Occurrence == occurrence).ExecuteDeleteAsync(token);
}
