namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// The way from an admission edge to the wake signal of the node it belongs to. An admission commits its message outside
/// the owner's own commits, so the owner would find that row at its next periodic poll. The hint tells the node that holds
/// the partition to read now. It is sent after the commit and is best effort: a lost hint costs the wait for the poll and
/// nothing else. The first signal attached stays until it is detached.
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class OwnerWake
{
    private IWakeSignal? _signal;

    internal void Attach(IWakeSignal signal) => Interlocked.CompareExchange(ref _signal, signal, null);

    internal void Detach(IWakeSignal signal) => Interlocked.CompareExchange(ref _signal, null, signal);

    // A signal routes by partition only, so any address in the partition reaches its owner.
    public void Send(IEnumerable<int> partitions)
    {
        if (Volatile.Read(ref _signal) is not { } signal) return;
        foreach (var partition in partitions) signal.Send(InstanceRef.In(partition, "wake"));
    }
}
