using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Kinds = Elsa.Workflows.Engine.Durable.Kinds;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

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
        return await Births(snapshot, tenant, reference)
            .Join(snapshot.Engine.Set<StoredActor>(), birth => birth.Actor, workflow => workflow.Id, (_, workflow) => (ActorStatus?)workflow.Status)
            .SingleOrDefaultAsync(token);
    }

    public async Task<string?> ReadStartFingerprintAsync(string tenant, string reference, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await Births(snapshot, tenant, reference).Select(birth => birth.Fingerprint).SingleOrDefaultAsync(token);
    }

    public async Task<bool> IsDeletedAsync(string tenant, string reference, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        var engine = snapshot.Engine;
        return await engine.Set<RootBirthEntity>().Where(birth => birth.Reference == reference)
            .Select(birth => (bool?)(birth.Tenant == tenant && engine.Set<StoredActor>().Any(row => row.Id == birth.Actor && row.Retired)))
            .SingleOrDefaultAsync(token) ?? true;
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

    public async Task<IReadOnlyList<PendingRootStartHeader>> ListPendingStartsAsync(string tenant, string? after, int limit, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        // A birth and its first message commit together. The first turn settles that message in the commit that adds the workflow to the list.
        // Preparations and retained receipts do not count. Some starts (including children) carry no executable label on the birth.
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

    private static IQueryable<RootBirthEntity> Births(StoreSnapshot snapshot, string tenant, string reference) =>
        snapshot.Engine.Set<RootBirthEntity>().Where(birth => birth.Tenant == tenant && birth.Reference == reference);
}
