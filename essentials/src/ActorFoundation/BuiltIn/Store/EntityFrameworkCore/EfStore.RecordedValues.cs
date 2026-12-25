using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private const int RecordedValueExpiryBatch = 200;

    internal sealed record RecordedValuesCheckpoint(WorkerRoot Root, long Revision, IReadOnlyList<ActorValueRecord> Values)
        : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            var dialect = EngineDialect.For(db);
            await using var engine = dialect.Open(db);
            // The values belong to the checkpoint that this transaction wrote: they get its end, or the time now while the run goes on.
            var checkpoint = await engine.Set<StoredActor>()
                .Where(row => row.Id == Root.Actor && row.Partition == Root.Partition && row.Tenant == Root.Tenant && row.Reference == Root.Reference &&
                    row.Revision == Revision && !row.Retired)
                .Select(row => new { EndedAt = row.TerminalRevision == row.Revision ? row.TerminalAt : null }).SingleOrDefaultAsync(token);
            if (checkpoint is null) return false;
            var recordedAt = checkpoint.EndedAt ?? await dialect.ReadTimeAsync(db, token);
            engine.AddRange(Values.Select((value, index) => new RecordedValueEntity
            {
                Tenant = Root.Tenant, Reference = Root.Reference, Revision = Revision, Ordinal = index + 1, Kind = (int)value.Kind, Key = value.Key,
                ActivityExecution = value.ActivityExecution, RecordedAt = recordedAt, Status = (int)value.Status, Size = value.Size,
                ExpiresAt = value is { Payload: not null, RetentionMilliseconds: { } retention } ? checked(recordedAt + retention) : null,
                Payload = value.Payload
            }));
            await engine.SaveChangesAsync(token);
            return true;
        }
    }

    internal async Task<IReadOnlyList<ActorRecordedValue>> ListRecordedValuesAsync(string tenant, string reference, string activityExecution,
        CancellationToken token)
    {
        await using var db = create();
        var dialect = EngineDialect.For(db);
        await using var transaction = await dialect.BeginReadAsync(db, token);
        await using var engine = dialect.Open(db);
        var now = await dialect.ReadTimeAsync(db, token);
        return await engine.Set<RecordedValueEntity>()
            .Where(row => row.Tenant == tenant && row.Reference == reference && row.ActivityExecution == activityExecution)
            .OrderBy(row => row.Revision).ThenBy(row => row.Ordinal)
            .Select(row => new ActorRecordedValue(row.Revision, row.Ordinal, (ActorRecordedValueKind)row.Kind, row.Key, activityExecution, row.RecordedAt,
                row.ExpiresAt <= now ? ActorRecordedValueStatus.Expired : (ActorRecordedValueStatus)row.Status, row.Size))
            .ToListAsync(token);
    }

    internal async Task<ActorRecordedValuePayload?> ReadRecordedValueAsync(string tenant, string reference, string activityExecution,
        long revision, int ordinal, string subject, string correlation, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlation);

        await using var db = create();
        var dialect = EngineDialect.For(db);
        await using var transaction = await dialect.BeginWriteAsync(db, token);
        await using var engine = dialect.Open(db);
        if (await HoldRecordedValueAsync(dialect, engine, tenant, reference, activityExecution, revision, ordinal, token) is not { } row) return null;
        var now = await dialect.ReadTimeAsync(db, token);
        if (row.ExpiresAt <= now) return new(ActorRecordedValueStatus.Expired, null);
        var status = (ActorRecordedValueStatus)row.Status;
        if (status != ActorRecordedValueStatus.Recorded) return new(status, null);

        engine.Add(new RecordedValueReadEntity
        {
            Id = Guid.NewGuid().ToString("N"), Tenant = tenant, Reference = reference, Revision = revision, Ordinal = ordinal, ReadAt = now,
            Subject = subject, Correlation = correlation
        });
        await engine.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return new(status, row.Payload);
    }

    internal async Task<bool> EraseRecordedValueAsync(string tenant, string reference, string activityExecution, long revision, int ordinal,
        CancellationToken token)
    {
        await using var db = create();
        var dialect = EngineDialect.For(db);
        await using var transaction = await dialect.BeginWriteAsync(db, token);
        await using var engine = dialect.Open(db);
        if (await HoldRecordedValueAsync(dialect, engine, tenant, reference, activityExecution, revision, ordinal, token) is not { } row) return false;
        if (row.Payload is not null)
        {
            (row.Status, row.ExpiresAt, row.Payload) = ((int)ActorRecordedValueStatus.Erased, null, null);
            await engine.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        }
        return true;
    }

    private static Task<RecordedValueEntity?> HoldRecordedValueAsync(EngineDialect dialect, ActorFoundationDbContext engine, string tenant, string reference,
        string activityExecution, long revision, int ordinal, CancellationToken token) =>
        dialect.Hold<RecordedValueEntity>(engine,
            "\"Tenant\" = {0} AND \"Reference\" = {1} AND \"Revision\" = {2} AND \"Ordinal\" = {3} AND \"ActivityExecution\" = {4}",
            tenant, reference, revision, ordinal, activityExecution).SingleOrDefaultAsync(token);

    internal async Task<int> ExpireRecordedValuesAsync(string tenant, CancellationToken token)
    {
        await using var db = create();
        var dialect = EngineDialect.For(db);
        await using var transaction = await dialect.BeginWriteAsync(db, token);
        await using var engine = dialect.Open(db);
        var now = await dialect.ReadTimeAsync(db, token);
        // Only the keys are read: the payloads that go can be large.
        var expired = await dialect.HoldFree<RecordedValueEntity>(engine, "\"Tenant\" = {0} AND \"ExpiresAt\" <= {1}",
                nameof(RecordedValueEntity.ExpiresAt), RecordedValueExpiryBatch, tenant, now)
            .Select(row => new RecordedValueEntity
            {
                Tenant = row.Tenant, Reference = row.Reference, Revision = row.Revision, Ordinal = row.Ordinal, Status = row.Status,
                ExpiresAt = row.ExpiresAt, Payload = Array.Empty<byte>()
            }).ToListAsync(token);
        if (expired.Count == 0) return 0;
        engine.AttachRange(expired);
        foreach (var row in expired) (row.Status, row.ExpiresAt, row.Payload) = ((int)ActorRecordedValueStatus.Expired, null, null);
        await engine.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return expired.Count;
    }
}
