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
    /// <param name="abort">Ends the repairs too.</param>
    public Task RunAsync(string chosen, CancellationToken stop, CancellationToken abort)
    {
        Machine[] machines =
        [
            .. cluster.Hosts.Select((host, index) => new Machine(host.Name, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(90), HostFaults(host, index, abort), token => ReviveAsync(host, token))),
            new Machine("postgres", TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(150), DatabaseFaults(), _ => Task.CompletedTask)
        ];
        var names = machines.SelectMany(machine => machine.Faults.Select(fault => $"{machine.Name} {fault.Name}")).ToArray();
        if (chosen is not ("all" or "none") && !names.Contains(chosen))
            throw new ArgumentException($"There is no fault '{chosen}'. Choose all, none, {string.Join(", ", names)}.");

        return Task.WhenAll(machines.Select((machine, index) =>
        {
            Fault[] faults = chosen == "all" ? machine.Faults : [.. machine.Faults.Where(fault => $"{machine.Name} {fault.Name}" == chosen)];
            return RepeatAsync(machine with { Faults = faults }, index, stop, abort);
        }));
    }

    private static Fault[] HostFaults(ElsaHost host, int index, CancellationToken abort)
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
                await host.StartAsync(abort);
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
                await host.StartAsync(abort);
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

    /// <summary>Starts a host again that ended by itself, as an orchestrator does.</summary>
    private async Task ReviveAsync(ElsaHost host, CancellationToken abort)
    {
        if (!host.HasFailed) return;
        findings.Add("host ended by itself", $"{host.Name} at {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm}", "Nobody stopped it. Its log says why.");
        await host.KillAsync();
        await host.StartAsync(abort);
    }

    private async Task RepeatAsync(Machine machine, int index, CancellationToken stop, CancellationToken abort)
    {
        // A generator for each machine, so the faults of one don't depend on how long those of another take.
        var random = new Random(seed + index);
        while (true)
        {
            try { await Task.Delay(machine.ShortestPause + random.NextDouble() * (machine.LongestPause - machine.ShortestPause), stop); }
            catch (OperationCanceledException) { return; }

            var name = machine.Name;
            try
            {
                await machine.ReviveAsync(abort);
                if (machine.Faults.Length == 0) continue;

                var fault = machine.Faults[random.Next(machine.Faults.Length)];
                var duration = random.NextDouble() * fault.Longest;
                name = $"{machine.Name} {fault.Name}";
                log.Write($"FAULT {name} for {duration.TotalSeconds:0} s");
                await fault.RunAsync(duration);
                log.Write($"      {machine.Name} repaired");
                _counts.AddOrUpdate(name, 1, (_, count) => count + 1);
            }
            catch (TimeoutException late) { findings.Add("no recovery", name, late.Message); }
            catch (Exception failed) when (!abort.IsCancellationRequested) { findings.Add(Findings.TestFailed, name, failed.ToString()); }
        }
    }

    private sealed record Machine(string Name, TimeSpan ShortestPause, TimeSpan LongestPause, Fault[] Faults, Func<CancellationToken, Task> ReviveAsync);

    private sealed record Fault(string Name, TimeSpan Longest, Func<TimeSpan, Task> RunAsync);
}
