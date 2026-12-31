using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Sets the capacity and clock of the real admission edge and controls what its owners report.</summary>
public static class PressureFixture
{
    public static RootAdmissionPressure LoadControl() => new RootAdmissionPressure(
            new(250_000, 200_000, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)),
            ordinaryCapacity: 256, operatorCapacity: 32, ordinaryRate: new(250_000, 250_000), operatorRate: new(100, 100));

    public static RootAdmissionPressure Create(TimeProvider clock, int ordinaryCapacity, int ordinaryBurst,
        int operatorBurst = 1, TimeSpan? sampleInterval = null, TimeSpan? heartbeatInterval = null) =>
        new(new(2, 1, sampleInterval ?? TimeSpan.FromSeconds(1), heartbeatInterval ?? TimeSpan.FromSeconds(1)),
            ordinaryCapacity, operatorCapacity: 1, ordinaryRate: new(1, ordinaryBurst), operatorRate: new(1, operatorBurst), clock);

    public static int HighWater(this RootAdmissionPressure pressure) => pressure.Backlog.HighWater;
    public static TimeSpan SampleInterval(this RootAdmissionPressure pressure) => pressure.Backlog.SampleInterval;
    public static void RefreshBacklog(this RootAdmissionPressure pressure, IReadOnlyDictionary<int, int> estimates) => pressure.Refresh(estimates);

    public static RootAdmissionPressure.Attempt BeginStart(this RootAdmissionPressure pressure, string tenant) =>
        pressure.BeginStart(tenant, new StartSpec("workflow", "one"));

    public static void RequireInlineStart(this RootAdmissionPressure pressure, string tenant)
    {
        using var attempt = pressure.BeginInlineStart(tenant, group: 0);
        attempt.RequireInlineStart();
    }

    public static Task SetBacklogAsync(this ActorDb db, int partition, int depth, CancellationToken token) =>
        db.Partitions.Where(row => row.Id == partition).ExecuteUpdateAsync(update => update.SetProperty(row => row.Backlog, depth), token);

    public static void AttachSignal(this OwnerWake wake, IWakeSignal signal) => wake.Attach(signal);
    public static void DetachSignal(this OwnerWake wake, IWakeSignal signal) => wake.Detach(signal);

    public const string SqliteMillisecondClock = SqliteCommitDialect.MillisecondClock;
}
