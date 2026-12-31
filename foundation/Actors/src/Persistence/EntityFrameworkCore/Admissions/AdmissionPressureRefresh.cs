using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Admissions;

/// <summary>Tells the admission pressure of a host what the database says: at the host's start, on demand, and with each node heartbeat.</summary>
/// <param name="create">Opens the store.</param>
/// <param name="pressure">The pressure that is told.</param>
internal sealed class AdmissionPressureRefresh(Func<ActorDb> create, RootAdmissionPressure pressure)
{
    private int? _partitionCount;   // a store's number of ordinary partitions never changes

    internal RootAdmissionPressure Pressure => pressure;

    /// <summary>A pressure of its own for a part of a host that was given none: read now, and again whenever the pressure asks.</summary>
    internal static async Task<RootAdmissionPressure> OpenStandaloneServerPressureAsync(Func<ActorDb> create, CancellationToken token)
    {
        var refresh = new AdmissionPressureRefresh(create, RootAdmissionPressure.CreateDefault());
        await refresh.PrimeAsync(token);
        refresh.Pressure.RefreshOnDemand(refresh.PrimeAsync);
        return refresh.Pressure;
    }

    /// <summary>Tells the pressure what the database says now, without a heartbeat: at the host's start, and when the pressure asks.</summary>
    internal async Task PrimeAsync(CancellationToken cancellationToken)
    {
        await using var db = create();
        await RefreshAsync(db, null, cancellationToken);
    }

    /// <summary>
    /// Reads the backlog of the deep partitions and which partitions have an owner elsewhere that is behind, and tells the pressure.
    /// With a heartbeat it also counts the starts that wait in the partitions of the owner whose heartbeat it is, and tells the brake.
    /// </summary>
    /// <param name="beat">The owner whose heartbeat this is, with the partitions that it holds and the store's time. Null on a host that only receives requests.</param>
    internal async Task RefreshAsync(ActorDb db, (string Node, IReadOnlyList<OwnedEpoch> Owned, long Now)? beat, CancellationToken cancellationToken)
    {
        var depths = await db.Partitions.Where(partition => partition.Backlog >= pressure.Backlog.LowWater)
            .ToDictionaryAsync(partition => partition.Id, partition => partition.Backlog, cancellationToken);
        pressure.Refresh(depths);

        // The owners of this host tell the brake themselves, without the delay of a heartbeat. An owner that died while its host was
        // behind keeps its partitions out of reach until another owner takes them, which is right: nobody works on them until then.
        var local = pressure.Brake.LocalNodes;
        _partitionCount ??= (await StoreIssuer.ReadAsync(db, cancellationToken)).PartitionCount;
        var behind = await db.Partitions.Where(partition => partition.Owner != null && !local.Contains(partition.Owner) &&
                db.Nodes.Any(owner => owner.Id == partition.Owner && owner.LagMs > 0))
            .Select(partition => partition.Id).ToListAsync(cancellationToken);
        pressure.Brake.Elsewhere(behind.ToHashSet(), _partitionCount.Value);
        if (beat is not var (node, owned, now)) return;
        var partitions = owned.Select(held => held.Partition).ToArray();
        // A start that an owner lost in a crash may never begin, so it does not count as waiting. The count reads every message that waits
        // in these partitions, through the index of messages that are not done, never the finished ones.
        var dialect = EngineDialect.For(db);
        await using var engine = dialect.Open(db);
        var waiting = await dialect.MessagesByDue(engine).CountAsync(row => partitions.Contains(row.Partition) && !row.Done &&
            row.Kind == Kinds.Start && row.Due <= now && row.Attempts == 0, cancellationToken);
        pressure.Brake.Counted(node, partitions.ToHashSet(), waiting);
    }
}
