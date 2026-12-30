using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Elsa.Actors.Durable;
using Elsa.Actors.Storage;
using Elsa.Actors.Admissions;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Elsa.Actors.Core;
namespace Elsa.Actors.Persistence.EntityFrameworkCore;

internal sealed class ActorReadStore(Func<CancellationToken,Task<StoreSnapshot>> open,
    Func<KeyValuePair<string,string>,ActorListKeys>? keys = null) : IActorReadStore
{
    public async Task<CommittedActorCheckpoint?> ReadCheckpointAsync(string tenant, string reference, CancellationToken token)
    {
        await using var snapshot = await open(token);
        return await EfStore.ReadFirstRootAsync(snapshot.Engine, tenant, reference, token) is { } root
            ? new(root.TypeData, root.State, (ActorStatus)root.Status, root.ParkAt is not null) : null;
    }

    public async Task<ActorStatus?> ReadStatusAsync(string tenant, string reference, CancellationToken token)
    {
        await using var snapshot = await open(token);
        return await ActorBirths.ReadStatusAsync(snapshot.Engine, tenant, reference, token);
    }

    public async Task<string?> ReadStartFingerprintAsync(string tenant, string reference, CancellationToken token)
    {
        await using var snapshot = await open(token);
        return await ActorBirths.ReadFingerprintAsync(snapshot.Engine, tenant, reference, token);
    }

    public async Task<bool> IsDeletedAsync(string tenant, string reference, CancellationToken token)
    {
        await using var snapshot = await open(token);
        return await ActorBirths.IsDeletedAsync(snapshot.Engine, tenant, reference, token);
    }

    public async Task<(RootListItem Item, long AsOf)?> ReadActorAsync(string tenant, string reference, CancellationToken token)
    {
        await using var snapshot = await open(token);
        return await new ActorListReader(snapshot, tenant, keys).ReadAsync(reference, token) is { } item ? (item, snapshot.Now) : null;
    }

    public async Task<RootListPage> ListActorsAsync(string tenant, ActorQuery query, ActorListBookmark after, int limit, CancellationToken token)
    {
        await using var snapshot = await open(token);
        return await new ActorListReader(snapshot, tenant, keys).ReadPageAsync(query, after, limit, token);
    }

    public async Task<RootLabelCounts> CountByLabelAsync(string tenant, string type, string label, CancellationToken token)
    {
        await using var snapshot = await open(token);
        return await new ActorListReader(snapshot, tenant, keys).CountByLabelAsync(type, label, token);
    }

    public async Task<RootJournalPage> ReadJournalAsync(string tenant, string reference, long fromPosition, int limit, CancellationToken token)
    {
        await using var snapshot = await open(token);
        return await snapshot.FindActorAsync(tenant, reference, token) is { } workflow
            ? await new JournalReader(snapshot, workflow).ReadPageAsync(fromPosition, limit, token) : new([], null, snapshot.Now);
    }

    public async Task<ActorSequencedJournalPage?> ReadSequencedJournalAsync(string tenant, string reference, long after, long? upper, int limit,
        CancellationToken token)
    {
        await using var snapshot = await open(token);
        return await snapshot.FindActorAsync(tenant, reference, token) is { } workflow
            ? await new JournalReader(snapshot, workflow).ReadEntriesAsync(after, upper, limit, token) : null;
    }

    public async Task<RootInboxPage> ReadInboxAsync(string tenant, string reference, long after, int limit, CancellationToken token)
    {
        await using var snapshot = await open(token);
        return new(await snapshot.FindActorAsync(tenant, reference, token) is { } workflow
            ? await new InboxReader(snapshot, workflow, reference).ReadPageAsync(after, limit, token) : [], snapshot.Now);
    }

    public async Task<ParkInboxSnapshot?> ReadParkInboxAsync(string tenant, string reference, long after, int limit, CancellationToken token)
    {
        await using var snapshot = await open(token);
        return await snapshot.FindActorAsync(tenant, reference, token) is { ParkAt: { } at, ParkRevision: { } revision } workflow
            ? new(await new InboxReader(snapshot, workflow, reference).ReadKeptPageAsync(after, limit, token), new(revision, at), workflow.Revision,
                snapshot.Now) : null;
    }

    public async Task<bool> CanRecoverAsync(string tenant, string reference, FoundationParkMark mark, RecoverMode mode, CancellationToken token)
    {
        await using var snapshot = await open(token);
        return await ParkReader.CanRecoverAsync(snapshot, tenant, reference, mark, mode, token);
    }

}
