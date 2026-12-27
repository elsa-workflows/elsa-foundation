using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    private const int RecordedValueExpiryBatch = 200;

    private static bool SupportsContributions(TurnCommit turn, TurnContributions contributions) =>
        contributions.Matches(turn) && contributions.Entries.All(entry => entry.Data is ActorValueRecord);

    private static QualifiedRootCheckpoint WithContributions(QualifiedRootCheckpoint checkpoint, TurnContributions? contributions) =>
        contributions is null ? checkpoint : checkpoint switch
        {
            FirstRootCheckpoint first => first with { Contributions = contributions },
            RootTurnCheckpoint next => next with { Contributions = contributions },
            _ => throw RootShape()
        };

    // The writer supplies the identity of the row it is saving and the time of this batch's ownership check.
    internal static void StageRecordedValues(EngineDbContext engine, TurnContributions? contributions, string tenant,
        string reference, long revision, long recordedAt)
    {
        if (contributions is null) return;
        foreach (var entry in contributions.Entries)
        {
            var value = (ActorValueRecord)entry.Data;
            engine.Add(new RecordedValueEntity
            {
                Tenant = tenant, Reference = reference, Revision = revision, Ordinal = entry.Ordinal, Kind = (int)value.Kind, Key = value.Key,
                ActivityExecution = value.ActivityExecution, RecordedAt = recordedAt, Status = (int)value.Status, Size = value.Size,
                ExpiresAt = value is { Payload: not null, RetentionMilliseconds: { } retention } ? checked(recordedAt + retention) : null,
                Payload = value.Payload
            });
        }
    }

    internal async Task<IReadOnlyList<ActorRecordedValue>> ListRecordedValuesAsync(string tenant, string reference, string activityExecution,
        CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        var now = snapshot.Now;
        return await snapshot.Engine.Set<RecordedValueEntity>()
            .Where(row => row.Tenant == tenant && row.Reference == reference && row.ActivityExecution == activityExecution)
            .OrderBy(row => row.Revision).ThenBy(row => row.Ordinal)
            .Select(row => new ActorRecordedValue(row.Revision, row.Ordinal, (ActorRecordedValueKind)row.Kind, row.Key, activityExecution, row.RecordedAt,
                row.ExpiresAt <= now ? ActorRecordedValueStatus.Expired : (ActorRecordedValueStatus)row.Status, row.Size))
            .ToListAsync(token);
    }

    internal Task<ActorRecordedValuePayload?> ReadRecordedValueAsync(string tenant, string reference, string activityExecution,
        long revision, int ordinal, string subject, string correlation, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlation);

        return StoreTransaction.RunAsync<ActorRecordedValuePayload?>(create, async (store, ct) =>
        {
            store.HasNoChanges = true;
            if (await HoldRecordedValueAsync(store, tenant, reference, activityExecution, revision, ordinal, ct) is not { } row) return null;
            var now = await store.Dialect.ReadTimeAsync(store.Db, ct);
            if (row.ExpiresAt <= now) return new(ActorRecordedValueStatus.Expired, null);
            var status = (ActorRecordedValueStatus)row.Status;
            if (status != ActorRecordedValueStatus.Recorded) return new(status, null);

            store.HasNoChanges = false;
            store.Engine.Add(new RecordedValueReadEntity
            {
                Id = Guid.NewGuid().ToString("N"), Tenant = tenant, Reference = reference, Revision = revision, Ordinal = ordinal, ReadAt = now,
                Subject = subject, Correlation = correlation
            });
            await store.Engine.SaveChangesAsync(ct);
            return new(status, row.Payload);
        }, token);
    }

    internal Task<bool> EraseRecordedValueAsync(string tenant, string reference, string activityExecution, long revision, int ordinal,
        CancellationToken token) => StoreTransaction.RunAsync(create, async (store, ct) =>
        {
            store.HasNoChanges = true;
            if (await HoldRecordedValueAsync(store, tenant, reference, activityExecution, revision, ordinal, ct) is not { } row) return false;
            if (row.Payload is null) return true;
            store.HasNoChanges = false;
            (row.Status, row.ExpiresAt, row.Payload) = ((int)ActorRecordedValueStatus.Erased, null, null);
            await store.Engine.SaveChangesAsync(ct);
            return true;
        }, token);

    private static Task<RecordedValueEntity?> HoldRecordedValueAsync(StoreTransaction store, string tenant, string reference,
        string activityExecution, long revision, int ordinal, CancellationToken token) =>
        store.Dialect.Hold<RecordedValueEntity>(store.Engine,
            "\"Tenant\" = {0} AND \"Reference\" = {1} AND \"Revision\" = {2} AND \"Ordinal\" = {3} AND \"ActivityExecution\" = {4}",
            tenant, reference, revision, ordinal, activityExecution).SingleOrDefaultAsync(token);

    internal Task<int> ExpireRecordedValuesAsync(string tenant, CancellationToken token) =>
        StoreTransaction.RunAsync(create, (store, ct) => ExpireRecordedValuesAsync(store, tenant, ct), token);

    private static async Task<int> ExpireRecordedValuesAsync(StoreTransaction store, string tenant, CancellationToken token)
    {
        var now = await store.Dialect.ReadTimeAsync(store.Db, token);
        // Only the keys are read: the payloads that go can be large.
        var expired = await store.Dialect.HoldFree<RecordedValueEntity>(store.Engine, "\"Tenant\" = {0} AND \"ExpiresAt\" <= {1}",
                nameof(RecordedValueEntity.ExpiresAt), RecordedValueExpiryBatch, tenant, now)
            .Select(row => new RecordedValueEntity
            {
                Tenant = row.Tenant, Reference = row.Reference, Revision = row.Revision, Ordinal = row.Ordinal, Status = row.Status,
                ExpiresAt = row.ExpiresAt, Payload = Array.Empty<byte>()
            }).ToListAsync(token);
        if (expired.Count == 0) return 0;
        store.Engine.AttachRange(expired);
        foreach (var row in expired) (row.Status, row.ExpiresAt, row.Payload) = ((int)ActorRecordedValueStatus.Expired, null, null);
        await store.Engine.SaveChangesAsync(token);
        return expired.Count;
    }
}
