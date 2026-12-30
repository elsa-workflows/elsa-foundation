namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Drives the ownership watchdog with a test clock and observes how it handled a stuck commit.</summary>
public sealed class WatchdogProbe(TimeSpan lease, Action<string> endProcess, Func<long> monotonic)
{
    private readonly Watchdog _watchdog = new(lease, endProcess, monotonic);
    public long Closed => _watchdog.Closed;
    public long LeftBehind => _watchdog.LeftBehind;
    public IWorkerStore Watch(IWorkerStore store) => _watchdog.Watch(store);
    public int Check() => _watchdog.Check();
}
