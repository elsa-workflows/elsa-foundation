using Elsa.Actors.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class DeliveryTransaction
{
    public async Task<StoredRecordedValue?> HoldRecordedValueAsync(RecordedValueKey key, CancellationToken token) =>
        await HoldRowAsync(key, token) is { } row
            ? new((ActorRecordedValueStatus)row.Status, row.ExpiresAt, CompressedContent.Decompress(row.Payload)) : null;

    public Task AddRecordedValueReadAsync(RecordedValueKey key, string subject, string correlation, long at, CancellationToken token)
    {
        store.Engine.Add(new RecordedValueReadEntity
        {
            Id = Guid.NewGuid().ToString("N"), Tenant = key.Tenant, Reference = key.Reference, Revision = key.Revision, Ordinal = key.Ordinal,
            ReadAt = at, Subject = subject, Correlation = correlation
        });
        return store.Engine.SaveChangesAsync(token);
    }

    public async Task<bool> EraseRecordedValueAsync(RecordedValueKey key, CancellationToken token)
    {
        if (await HoldRowAsync(key, token) is not { } row) return false;
        if (row.Payload is not null) await RemovePayloadsAsync([row], ActorRecordedValueStatus.Erased, token);
        return true;
    }

    public async Task<int> ExpireRecordedValuesAsync(string tenant, long now, int limit, CancellationToken token)
    {
        // Only the keys are read: the payloads that go can be large.
        var expired = await store.Db.HoldFree<RecordedValueEntity>(store.Engine, "\"Tenant\" = {0} AND \"ExpiresAt\" <= {1}",
                nameof(RecordedValueEntity.ExpiresAt), limit, tenant, now)
            .Select(row => new RecordedValueEntity
            {
                Tenant = row.Tenant, Reference = row.Reference, Revision = row.Revision, Ordinal = row.Ordinal, Status = row.Status,
                ExpiresAt = row.ExpiresAt, Payload = Array.Empty<byte>()
            }).ToListAsync(token);
        store.Engine.AttachRange(expired);
        await RemovePayloadsAsync(expired, ActorRecordedValueStatus.Expired, token);
        return expired.Count;
    }

    private Task<RecordedValueEntity?> HoldRowAsync(RecordedValueKey key, CancellationToken token) =>
        store.Db.Hold<RecordedValueEntity>(store.Engine,
            "\"Tenant\" = {0} AND \"Reference\" = {1} AND \"Revision\" = {2} AND \"Ordinal\" = {3} AND \"ActivityExecution\" = {4}",
            key.Tenant, key.Reference, key.Revision, key.Ordinal, key.ActivityExecution).SingleOrDefaultAsync(token);

    private Task RemovePayloadsAsync(IReadOnlyList<RecordedValueEntity> rows, ActorRecordedValueStatus status, CancellationToken token)
    {
        foreach (var row in rows) (row.Status, row.ExpiresAt, row.Payload) = ((int)status, null, null);
        return store.Engine.SaveChangesAsync(token);
    }
}
