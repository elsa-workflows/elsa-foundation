using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using StoredPartition = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.PartitionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>A message to one node: a partition with new work, or a live reply.</summary>
internal readonly record struct NodeSignal(int? Partition, string? Reply);

/// <summary>The rows through which nodes reach each other on a database that can't notify its clients.</summary>
internal sealed class NodeSignalStore(Func<EngineDb> create, string node)
{
    /// <summary>Takes the oldest signals to this node. The rows are deleted first, so that a signal arrives at most once.</summary>
    internal async Task<IReadOnlyList<NodeSignal>> TakeAsync(int max, CancellationToken token)
    {
        await using var db = create();
        await using var engine = EngineDialect.For(db).Open(db);
        var rows = await engine.Set<NodeSignalEntity>().AsNoTracking().Where(signal => signal.Node == node)
            .OrderBy(signal => signal.Id).Take(max).ToListAsync(token);
        if (rows.Count == 0) return [];
        var ids = rows.Select(signal => signal.Id).ToArray();
        await engine.Set<NodeSignalEntity>().Where(signal => ids.Contains(signal.Id)).ExecuteDeleteAsync(token);
        return [.. rows.Select(signal => new NodeSignal(signal.Partition, signal.Reply))];
    }

    internal async Task SendReplyAsync(string destination, string reply, CancellationToken token)
    {
        await using var db = create();
        await using var engine = EngineDialect.For(db).Open(db);
        engine.Add(new NodeSignalEntity { Node = destination, Reply = reply });
        await engine.SaveChangesAsync(token);
    }

    /// <summary>Tells the nodes that own <paramref name="partitions"/> that there is work, except <paramref name="told"/>.</summary>
    internal async Task WakeOwnersAsync(IReadOnlyCollection<int> partitions, IEnumerable<string> told, CancellationToken token)
    {
        await using var db = create();
        await using var engine = EngineDialect.For(db).Open(db);
        engine.AddRange(await engine.Set<StoredPartition>()
            .Where(partition => partitions.Contains(partition.Id) && partition.Owner != null && !told.Contains(partition.Owner))
            .Select(partition => new NodeSignalEntity { Node = partition.Owner!, Partition = partition.Id }).ToListAsync(token));
        await engine.SaveChangesAsync(token);
    }
}
