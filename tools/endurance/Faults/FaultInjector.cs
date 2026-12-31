using System.Collections.Concurrent;
using System.Diagnostics;
using Elsa.Endurance.Checks;
using Elsa.Endurance.Cluster;

namespace Elsa.Endurance.Faults;

/// <summary>
/// Breaks the cluster all the time. Each host and the database have faults of their own, so several things can be broken at once.
/// A fault repairs itself before the next one of the same machine begins. After every round everything is repaired, and then all hosts
/// have to work again.
/// </summary>
internal sealed class FaultInjector
{
    private static readonly TimeSpan Round = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan LongestRecovery = TimeSpan.FromMinutes(2);

    private readonly ElsaCluster _cluster;
    private readonly PostgresServer _postgres;
    private readonly EngineDatabase _database;
    private readonly EnduranceSettings _settings;
    private readonly RunLog _log;
    private readonly Findings _findings;
    private readonly Machine[] _machines;
    private readonly ConcurrentDictionary<string, int> _counts = new();

    /// <exception cref="ArgumentException">The settings name a fault that doesn't exist, or the run is too short for an upgrade.</exception>
    public FaultInjector(ElsaCluster cluster, PostgresServer postgres, EngineDatabase database, EnduranceSettings settings, RunLog log, Findings findings)
    {
        (_cluster, _postgres, _database, _settings, _log, _findings) = (cluster, postgres, database, settings, log, findings);
        if (settings.UpgradeTo is not null && settings.Duration < Round * cluster.Hosts.Count * 2)
            throw new ArgumentException($"An upgrade of {cluster.Hosts.Count} hosts needs a run of at least {Round * cluster.Hosts.Count * 2}.");
        Machine[] machines =
        [
            .. cluster.Hosts.Select((host, index) => new Machine(host.Name, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(90), HostFaults(host, index), abort => ReviveAsync(host, abort))),
            new Machine("postgres", TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(150), DatabaseFaults(), _ => Task.CompletedTask)
        ];
        var names = machines.SelectMany(machine => machine.Faults.Select(machine.NameOf)).ToArray();
        if (settings.Faults is not (EnduranceSettings.AllFaults or EnduranceSettings.NoFaults) && !names.Contains(settings.Faults))
            throw new ArgumentException($"There is no fault '{settings.Faults}'. Choose all, none, {string.Join(", ", names)}.");

        // A generator for each machine, so the faults of one don't depend on how long those of another take.
        _machines =
        [
            .. machines.Select((machine, index) => machine with
            {
                Random = new Random(settings.Seed + index),
                Faults = settings.Faults == EnduranceSettings.AllFaults ? machine.Faults : [.. machine.Faults.Where(fault => machine.NameOf(fault) == settings.Faults)]
            })
        ];
    }

    public IReadOnlyDictionary<string, int> Counts => _counts;

    /// <summary>Runs until <paramref name="stop"/>, and returns when everything is repaired.</summary>
    /// <param name="stop">Ends the faults.</param>
    /// <param name="abort">Ends the repairs too.</param>
    public async Task RunAsync(CancellationToken stop, CancellationToken abort)
    {
        var started = Stopwatch.StartNew();
        var outdated = new Queue<ElsaHost>(_settings.UpgradeTo is null ? [] : _cluster.Hosts);
        while (!stop.IsCancellationRequested)
        {
            // One round before the half, so that the last hosts of a short run get their turn too. A host that is down holds up the next upgrade.
            if (started.Elapsed >= _settings.Duration / 2 - Round && _cluster.Hosts.All(host => host.IsRunning) && outdated.TryDequeue(out var next)) await UpgradeAsync(next, abort);

            using var round = CancellationTokenSource.CreateLinkedTokenSource(stop);
            round.CancelAfter(Round);
            await Task.WhenAll(_machines.Select(machine => BreakAsync(machine, round.Token, abort)));
            await CheckHostsAsync(abort);
        }

        if (outdated.Count > 0) _findings.Add(Findings.TestFailed, "upgrade", $"The run ended before {string.Join(", ", outdated.Select(host => host.Name))} got the new image.");
    }

    private async Task UpgradeAsync(ElsaHost host, CancellationToken abort)
    {
        _log.Write($"UPGRADE {host.Name} to {_settings.UpgradeTo}");
        await TryAsync($"{host.Name} upgrade", async () =>
        {
            await host.UpgradeAsync(_settings.UpgradeTo!, abort);
            _log.Write($"      {host.Name} upgraded");
            _counts[$"{host.Name} upgraded"] = 1;
        }, abort);
        await CheckHostsAsync(abort);
    }

    /// <summary>Checks, while nothing is broken, that every host runs and gets a share of the work.</summary>
    public async Task CheckHostsAsync(CancellationToken abort)
    {
        foreach (var machine in _machines) await TryAsync(machine.Name, () => machine.ReviveAsync(abort), abort);

        var waited = Stopwatch.StartNew();
        while (await _database.CountWorkingHostsAsync(abort) is var working && working < _cluster.Hosts.Count)
        {
            if (waited.Elapsed > LongestRecovery)
            {
                _findings.Add("host takes no part", $"{DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm}", $"Only {working} of {_cluster.Hosts.Count} hosts own work, {LongestRecovery} after everything was repaired.");
                return;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), abort);
        }
    }

    private static Fault[] HostFaults(ElsaHost host, int index)
    {
        Fault[] everyHost =
        [
            new("reloaded", TimeSpan.Zero, (_, abort) => host.ReloadAsync(abort)),
            new("network cut", TimeSpan.FromSeconds(20), async (duration, _) =>
            {
                host.Database.Cut();
                await Task.Delay(duration);
                host.Database.Restore();
            }),
            new("network silent", TimeSpan.FromSeconds(60), async (duration, _) =>
            {
                host.Database.Freeze();
                await Task.Delay(duration);
                host.Database.Restore();
            })
        ];

        // No fault takes the first host down: that keeps the cluster reachable, and one process has to live for the whole run to see a leak.
        if (index == 0) return everyHost;
        return
        [
            .. everyHost,
            new("killed", TimeSpan.FromSeconds(20), (duration, abort) => ReplaceAsync(host, host.KillAsync, duration, abort)),
            new("without power", TimeSpan.FromSeconds(20), (duration, abort) => ReplaceAsync(host, host.LosePowerAsync, duration, abort)),
            new("redeployed", TimeSpan.FromSeconds(5), (duration, abort) => ReplaceAsync(host, host.StopAsync, duration, abort)),
            new("paused", TimeSpan.FromSeconds(40), async (duration, _) =>
            {
                await host.PauseAsync();
                await Task.Delay(duration);
                await host.ResumeAsync();
            })
        ];
    }

    private static async Task ReplaceAsync(ElsaHost host, Func<Task> end, TimeSpan downtime, CancellationToken abort)
    {
        await end();
        await Task.Delay(downtime, abort);
        await host.StartAsync(abort);
    }

    private Fault[] DatabaseFaults() =>
    [
        new("sessions ended", TimeSpan.Zero, (_, _) => _postgres.EndSessionsAsync()),
        new("restarted", TimeSpan.Zero, (_, _) => _postgres.RestartAsync()),
        new("crashed", TimeSpan.FromSeconds(10), (duration, _) => _postgres.CrashAsync(duration)),
        new("hangs", TimeSpan.FromSeconds(60), (duration, _) => _postgres.HangAsync(duration))
    ];

    /// <summary>Starts a host again that ended by itself, or that the last fault left behind, as an orchestrator does.</summary>
    private async Task ReviveAsync(ElsaHost host, CancellationToken abort)
    {
        if (host.IsRunning) return;
        if (host.IsReady) _findings.Add("host ended by itself", $"{host.Name} at {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm}", "Nobody stopped it. Its log says why.");
        await host.KillAsync();
        await host.StartAsync(abort);
    }

    private async Task BreakAsync(Machine machine, CancellationToken stop, CancellationToken abort)
    {
        while (true)
        {
            try { await Task.Delay(machine.ShortestPause + machine.Random.NextDouble() * (machine.LongestPause - machine.ShortestPause), stop); }
            catch (OperationCanceledException) { return; }

            await TryAsync(machine.Name, () => machine.ReviveAsync(abort), abort);
            if (machine.Faults.Length == 0) continue;

            var fault = machine.Faults[machine.Random.Next(machine.Faults.Length)];
            var name = machine.NameOf(fault);
            var duration = machine.Random.NextDouble() * fault.Longest;
            _log.Write($"FAULT {name} for {duration.TotalSeconds:0} s");
            await TryAsync(name, () => fault.RunAsync(duration, abort), abort);
            _log.Write($"      {machine.Name} repaired");
            _counts.AddOrUpdate(name, 1, (_, count) => count + 1);
        }
    }

    private async Task TryAsync(string name, Func<Task> action, CancellationToken abort)
    {
        try { await action(); }
        catch (TimeoutException late) { _findings.Add("no recovery", name, late.Message); }
        catch (Exception failed) when (!abort.IsCancellationRequested) { _findings.Add(Findings.TestFailed, name, failed.ToString()); }
    }

    private sealed record Machine(string Name, TimeSpan ShortestPause, TimeSpan LongestPause, Fault[] Faults, Func<CancellationToken, Task> ReviveAsync)
    {
        public Random Random { get; init; } = Random.Shared;

        public string NameOf(Fault fault) => $"{Name} {fault.Name}";
    }

    /// <param name="Longest">How long the fault lasts at most, repairs not included.</param>
    private sealed record Fault(string Name, TimeSpan Longest, Func<TimeSpan, CancellationToken, Task> RunAsync);
}
