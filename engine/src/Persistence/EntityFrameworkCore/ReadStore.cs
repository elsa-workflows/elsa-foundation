using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Reads workflows for hosts and operators, each time from one snapshot.</summary>
internal sealed class ReadStore(Func<EngineDb> create) : IReadStore
{
    public async Task<CommittedActorCheckpoint?> ReadCheckpointAsync(string tenant, string reference, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await EfStore.ReadFirstRootAsync(snapshot.Engine, tenant, reference, token) is { } root
            ? new(root.TypeData, root.State, (ActorStatus)root.Status, root.ParkAt is not null) : null;
    }

    public async Task<ActorStatus?> ReadStatusAsync(string tenant, string reference, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await ActorBirths.ReadStatusAsync(snapshot.Engine, tenant, reference, token);
    }

    public async Task<string?> ReadStartFingerprintAsync(string tenant, string reference, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await ActorBirths.ReadFingerprintAsync(snapshot.Engine, tenant, reference, token);
    }

    public async Task<bool> IsDeletedAsync(string tenant, string reference, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await ActorBirths.IsDeletedAsync(snapshot.Engine, tenant, reference, token);
    }

    public async Task<(RootListItem Item, long AsOf)?> ReadActorAsync(string tenant, string reference, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await new ActorListReader(snapshot, tenant).ReadAsync(reference, token) is { } item ? (item, snapshot.Now) : null;
    }

    public async Task<RootListPage> ListActorsAsync(string tenant, ActorQuery query, ActorListBookmark after, int limit, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await new ActorListReader(snapshot, tenant).ReadPageAsync(query, after, limit, token);
    }

    public async Task<IReadOnlyList<PendingRootStartHeader>> ReadPendingStartsAsync(string tenant, string? after, int limit, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        var page = await ActorBirths.ReadPendingAsync(snapshot.Engine, tenant, after, limit, token);
        return page.ConvertAll(row => CreatorRows.Header(row.Reference, row.Start));
    }

    public async Task<RootJournalPage> ReadJournalAsync(string tenant, string reference, long fromPosition, int limit, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await snapshot.FindWorkflowAsync(tenant, reference, token) is { } workflow
            ? await new JournalReader(snapshot, workflow).ReadPageAsync(fromPosition, limit, token) : new([], null, snapshot.Now);
    }

    public async Task<ActorSequencedJournalPage?> ReadSequencedJournalAsync(string tenant, string reference, long after, long? upper, int limit,
        CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await snapshot.FindWorkflowAsync(tenant, reference, token) is { } workflow
            ? await new JournalReader(snapshot, workflow).ReadEntriesAsync(after, upper, limit, token) : null;
    }

    public async Task<RootInboxPage> ReadInboxAsync(string tenant, string reference, long after, int limit, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return new(await snapshot.FindWorkflowAsync(tenant, reference, token) is { } workflow
            ? await new InboxReader(snapshot, workflow, reference).ReadPageAsync(after, limit, token) : [], snapshot.Now);
    }

    public async Task<ParkInboxSnapshot?> ReadParkInboxAsync(string tenant, string reference, long after, int limit, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await snapshot.FindWorkflowAsync(tenant, reference, token) is { ParkAt: { } at, ParkRevision: { } revision } workflow
            ? new(await new InboxReader(snapshot, workflow, reference).ReadKeptPageAsync(after, limit, token), new(revision, at), workflow.Revision,
                snapshot.Now) : null;
    }

    public async Task<bool> CanRecoverAsync(string tenant, string reference, FoundationParkMark mark, RecoverMode mode, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await ParkReader.CanRecoverAsync(snapshot.Db, tenant, reference, mark, mode, token);
    }

    public async Task<ActorTerminalOutput?> ReadTerminalOutputAsync(string tenant, string reference, long endedAt, bool includeValues, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await snapshot.Engine.Set<TerminalOutputEntity>()
            .Where(row => row.Tenant == tenant && row.Reference == reference && row.CapturedAt == endedAt)
            .Select(row => new ActorTerminalOutput(row.CapturedAt, row.Names, row.Output == null, includeValues ? row.Output : null))
            .SingleOrDefaultAsync(token);
    }

    public async Task<ActorPlaybackPage?> ReadPlaybackAsync(string tenant, string reference, ActorPlaybackQuery query, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await snapshot.FindWorkflowAsync(tenant, reference, token) is { } workflow
            ? await new PlaybackReader(snapshot, workflow).ReadAsync(query, token) : null;
    }

    public async Task<RecordedValueList> ListRecordedValuesAsync(string tenant, string reference, string activityExecution, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        var rows = await snapshot.Engine.Set<RecordedValueEntity>()
            .Where(row => row.Tenant == tenant && row.Reference == reference && row.ActivityExecution == activityExecution)
            .OrderBy(row => row.Revision).ThenBy(row => row.Ordinal)
            .Select(row => ValueTuple.Create(new ActorRecordedValue(row.Revision, row.Ordinal, (ActorRecordedValueKind)row.Kind, row.Key, activityExecution,
                row.RecordedAt, (ActorRecordedValueStatus)row.Status, row.Size), row.ExpiresAt))
            .ToListAsync(token);
        return new(rows, snapshot.Now);
    }
}
