using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

public sealed class BrakeProbe(RootAdmissionPressure pressure)
{
    public bool IsBehind => pressure.Brake.IsBehind();
    public bool IsBehindEverywhere => pressure.Brake.IsBehindEverywhere();
    public bool IsBehindAt(int partition) => pressure.Brake.IsBehindAt(partition);
    public int? ToPublish(string node) => pressure.Brake.ToPublish(node);
    public void Counted(string node, IReadOnlySet<int> owned, int waiting) => pressure.Brake.Counted(node, owned, waiting);
    public void Worked(string node, TimeSpan time, int starts) => pressure.Brake.Worked(node, time, starts);
    public void Elsewhere(IReadOnlySet<int> behind, int partitions) => pressure.Brake.Elsewhere(behind, partitions);

    public static Task<int> ReadLagAsync(ActorDb db, string node, CancellationToken token) =>
        db.Nodes.Where(row => row.Id == node).Select(row => row.LagMs).SingleAsync(token);

    public static Task SetLagAsync(ActorDb db, string node, int milliseconds, CancellationToken token) =>
        db.Nodes.Where(row => row.Id == node).ExecuteUpdateAsync(set => set.SetProperty(row => row.LagMs, milliseconds), token);
}
