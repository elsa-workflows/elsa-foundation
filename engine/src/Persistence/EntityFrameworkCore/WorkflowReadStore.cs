using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Reads workflow projections and manages access to recorded values outside the owner loop.</summary>
internal sealed class WorkflowReadStore(Func<EngineDb> create) : IWorkflowReadStore
{
    private const int RecordedValueExpiryBatch = 200;

    public async Task<IReadOnlyList<PendingRootStartHeader>> ReadPendingStartsAsync(string tenant, string? after,
        int limit, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        // A birth and its first message commit together. The first turn settles that message in
        // the commit that adds the run to the list. Preparations and retained receipts do not count.
        // Some starts (including children) carry no executable label on the birth.
        var creators = snapshot.Engine.Set<StoredMessage>().Where(message => !message.Done && message.InboxScope == 0 && message.Kind == Kinds.Start);
        var page = await (
            from message in creators
            join birth in snapshot.Engine.Set<RootBirthEntity>() on message.Target equals birth.Actor
            where birth.Tenant == tenant && birth.Creator == message.Id && birth.Partition == message.Partition &&
                  (after == null || string.Compare(birth.Reference, after) > 0)
            orderby birth.Reference
            select new { birth.Reference, message.Start }).Take(limit).ToListAsync(token);
        return page.ConvertAll(row => CreatorRows.Header(row.Reference, row.Start));
    }

    public async Task<ActorTerminalOutput?> ReadRootTerminalOutputAsync(string tenant, string reference, long endedAt, bool includeValues, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await snapshot.Engine.Set<TerminalOutputEntity>()
            .Where(row => row.Tenant == tenant && row.Reference == reference && row.CapturedAt == endedAt)
            .Select(row => new ActorTerminalOutput(row.CapturedAt, row.Names, row.Output == null, includeValues ? row.Output : null))
            .SingleOrDefaultAsync(token);
    }

    public async Task<ActorPlaybackPage?> ReadRootPlaybackAsync(string tenant, string reference, ActorPlaybackQuery query, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Limit, 100);
        if (query.Position < 0 || query.UpperSequence < 0 || query.RetainedAfterSequence < 0) throw new ArgumentOutOfRangeException(nameof(query));
        if (query.IncludeDescendants && query.Activity is null)
            throw new ArgumentException("Descendant playback requires an exact activity scope.", nameof(query));
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await snapshot.FindWorkflowAsync(tenant, reference, token) is { } workflow
            ? await new PlaybackReader(snapshot, workflow).ReadAsync(query, token) : null;
    }

    public async Task<IReadOnlyList<ActorRecordedValue>> ListRecordedValuesAsync(string tenant, string reference, string activityExecution,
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

    public Task<ActorRecordedValuePayload?> ReadRecordedValueAsync(string tenant, string reference, string activityExecution,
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

    public Task<bool> EraseRecordedValueAsync(string tenant, string reference, string activityExecution, long revision, int ordinal,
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

    public Task<int> ExpireRecordedValuesAsync(string tenant, CancellationToken token) =>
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
