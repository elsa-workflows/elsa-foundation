using System.Diagnostics;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>Ends an owner process abruptly and watches how another node takes its partition.</summary>
internal static class PostgresClusterExit
{
    internal static async Task ObserveAsync(Func<EngineDb> open, int partition, string peer, long epoch, string survivor,
        Process child, CancellationToken stop)
    {
        await using var db = open();
        child.Kill();
        await child.WaitForExitAsync(stop);
        if (child.ExitCode == 0) throw new InvalidOperationException("Expected the fixture peer to exit abruptly.");
        var lease = await db.Set<NodeEntity>().Where(node => node.Id == peer).Select(node => node.LeaseUntil).SingleAsync(stop);
        var (owner, exited) = await ReadAsync(stop);
        if (owner.Owner != peer || owner.Epoch != epoch || lease <= exited)
            throw new InvalidOperationException("The exited peer must still own its partition under a live lease.");

        // The time bound includes the remaining live interval, one lease and two membership windows.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(lease - exited) + Defaults.Lease + TimeSpan.FromSeconds(4));
        long now;
        do
        {
            await Task.Delay(20, deadline.Token);
            (owner, now) = await ReadAsync(deadline.Token);
        } while (owner.Owner == peer);
        if (owner.Owner != survivor || owner.Epoch != epoch + 1 || !owner.Died || now <= lease)
            throw new InvalidOperationException("Expected one direct takeover from the exited peer after its database lease expired.");
        Console.WriteLine($"ok peer exit {child.Id}, partition {partition}, live lease after exit {lease - exited} ms, " +
            $"takeover seen {now - lease} ms after expiry, epochs {epoch}->{owner.Epoch}");

        // The clock is read after the owner, so a takeover before the lease expired shows a time before the expiry.
        async Task<(PartitionEntity Owner, long Now)> ReadAsync(CancellationToken token)
        {
            var row = await db.Partitions.AsNoTracking().SingleAsync(row => row.Id == partition, token);
            return (row, await EngineDialect.For(db).ReadTimeAsync(db, token));
        }
    }
}
