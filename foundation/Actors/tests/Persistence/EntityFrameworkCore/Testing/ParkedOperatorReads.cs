using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Observe how the production actor reader presents a park and its kept inputs.</summary>
public sealed class ParkedOperatorReads(Func<ActorDb> create)
{
    public const string VersionTable = StoreVersionEntity.Table;

    private readonly ActorReadStore _reads = new(token => StoreSnapshot.OpenActorSnapshotAsync(create, token));

    public sealed record InboxEntry(string Id, string Kind, short? KeptBy);
    public sealed record ActorRow(InstanceStatus Status, long? EndedAt, long? TerminalRevision, long? ParkAt, string? ParkFault);

    public async Task<InboxEntry[]> ReadInboxAsync(string tenant, string reference, long after, int limit, CancellationToken token)
    {
        var page = await _reads.ReadInboxAsync(tenant, reference, after, limit, token);
        return [.. page.Rows.Select(row => new InboxEntry(row.Id, row.Kind, (short?)row.KeptBy))];
    }

    public async Task<ActorRow?> ReadActorAsync(string tenant, string reference, CancellationToken token)
    {
        if (await _reads.ReadActorAsync(tenant, reference, token) is not { } read) return null;
        var item = read.Item;
        return new(item.Status, item.EndedAt, item.TerminalRevision, item.ParkAt, item.ParkFault);
    }
}
