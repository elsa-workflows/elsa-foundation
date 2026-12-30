using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class DeliveryTransaction
{
    // What an outgoing event takes besides its payload, at most.
    private const int OutgoingEventOverheadBytes = 2048;

    public Task<string?> ReadOutboxTenantAsync(CancellationToken token) => RootAuthoredStandaloneEvents.ReadTenantAsync(store.Db, token);

    public async Task<IReadOnlyList<OutgoingEvent>> ReadOutgoingEventsAsync(AuthoredStandaloneEventCursor? after, int limit, CancellationToken token)
    {
        var (time, occurrence) = (after?.CommittedAt ?? 0, after?.Occurrence ?? "");
        var ordered = store.Engine.Set<AuthoredEventTransferEntity>().AsNoTracking()
            .Where(row => row.CommittedAt >= time && (row.CommittedAt != time || string.Compare(row.Occurrence, occurrence) > 0))
            .OrderBy(row => row.CommittedAt).ThenBy(row => row.Occurrence)
            .Select(row => new SizedRow<AuthoredEventTransferEntity>
            {
                Row = row, Bytes = ActorMappings.ByteCount(row.Payload ?? "") + (long)OutgoingEventOverheadBytes
            });
        var page = await EngineDb.ReadPageAsync(ordered, limit, FoundationMetadataLimits.MessageContentBytes, token);
        return page.Rows.ConvertAll(row => new OutgoingEvent(row.Occurrence, row.Publisher, row.Partition, row.EventName,
            (row.Payload, row.PayloadEscaped), row.CommittedAt, row.Fingerprint));
    }

    public async Task<bool> TryRemoveOutgoingEventAsync(string occurrence, string fingerprint, CancellationToken token) =>
        await store.Engine.Set<AuthoredEventTransferEntity>().Where(row => row.Occurrence == occurrence && row.Fingerprint == fingerprint)
            .ExecuteDeleteAsync(token) == 1;
}
