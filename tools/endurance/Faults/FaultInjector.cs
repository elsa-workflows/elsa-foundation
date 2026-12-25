using System.Collections.Concurrent;
using Elsa.Endurance.Checks;
using Elsa.Endurance.Cluster;

namespace Elsa.Endurance.Faults;

/// <summary>
/// Breaks the cluster all the time. Each host and the database have faults of their own, so several things can be broken at once.
/// A fault repairs itself before the next one of the same machine begins.
/// </summary>
internal sealed class FaultInjector(ElsaCluster cluster, PostgresServer postgres, int seed, RunLog log, Findings findings)
{
    private readonly ConcurrentDictionary<string, int> _counts = new();

    public IReadOnlyDictionary<string, int> Counts => _counts;

    /// <summary>Runs until <paramref name="stop"/>, and returns when everything is repaired.</summary>
    /// <param name="chosen">See <see cref="EnduranceSettings.Faults"/>.</param>
    /// <param name="stop">Ends the faults.</param>
    public Task RunAsync(string chosen, CancellationToken stop)
    {
        return Task.WhenAll(
            [.. cluster.Hosts.Select((host, index) => RepeatAsync(host.Name, index, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(90), Choose(host.Name, HostFaults(host, index)), stop)),
             RepeatAsync("postgres", cluster.Hosts.Count, TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(150), Choose("postgres", DatabaseFaults()), stop)]);

        Fault[] Choose(string machine, Fault[] faults) => chosen == "all" ? faults : [.. faults.Where(fault => $"{machine} {fault.Name}" == chosen)];
    }

    private static Fault[] HostFaults(ElsaHost host, int index)
    {
        Fault[] network =
        [
            new("network cut", TimeSpan.FromSeconds(20), async duration =>
            {
                host.Database.Cut();
                await Task.Delay(duration);
                host.Database.Restore();
            }),
            new("network frozen", TimeSpan.FromSeconds(30), async duration =>
            {
                host.Database.Freeze();
                await Task.Delay(duration);
                host.Database.Restore();
            })
        ];

        // The first host never goes down: that keeps the cluster reachable, and one process has to live for the whole run to see a leak.
        if (index == 0) return network;
        return
        [
            .. network,
            new("killed", TimeSpan.FromSeconds(20), async duration =>
            {
                await host.KillAsync();
                await Task.Delay(duration);
                await host.StartAsync(CancellationToken.None);
            }),
            new("paused", TimeSpan.FromSeconds(40), async duration =>
            {
                await host.PauseAsync();
                await Task.Delay(duration);
                await host.ResumeAsync();
            }),
            new("redeployed", TimeSpan.FromSeconds(5), async duration =>
            {
                await host.StopAsync();
                await Task.Delay(duration);
                await host.StartAsync(CancellationToken.None);
            })
        ];
    }

    private Fault[] DatabaseFaults() =>
    [
        new("sessions ended", TimeSpan.Zero, _ => postgres.EndSessionsAsync()),
        new("restarted", TimeSpan.Zero, _ => postgres.RestartAsync()),
        new("crashed", TimeSpan.FromSeconds(10), postgres.CrashAsync),
        new("hangs", TimeSpan.FromSeconds(20), postgres.HangAsync)
    ];

    private async Task RepeatAsync(string machine, int index, TimeSpan shortestPause, TimeSpan longestPause, Fault[] faults, CancellationToken stop)
    {
        if (faults.Length == 0) return;

        // A generator for each machine, so the faults of one don't depend on how long those of another take.
        var random = new Random(seed + index);
        while (true)
        {
            try { await Task.Delay(shortestPause + random.NextDouble() * (longestPause - shortestPause), stop); }
            catch (OperationCanceledException) { return; }

            var fault = faults[random.Next(faults.Length)];
            var duration = random.NextDouble() * fault.Longest;
            log.Write($"FAULT {machine} {fault.Name} for {duration.TotalSeconds:0} s");
            try
            {
                await fault.RunAsync(duration);
                log.Write($"      {machine} repaired");
            }
            catch (Exception failed) when (failed is InvalidOperationException or TimeoutException)
            {
                // The run goes on, and the next kill gives this host a new start.
                findings.Add("no recovery", $"{machine} {fault.Name}", failed.Message);
            }

            _counts.AddOrUpdate($"{machine} {fault.Name}", 1, (_, count) => count + 1);
        }
    }

    private sealed record Fault(string Name, TimeSpan Longest, Func<TimeSpan, Task> RunAsync);
}
