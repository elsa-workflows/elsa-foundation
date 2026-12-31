using Elsa.Endurance.Checks;
using Elsa.Endurance.Cluster;
using Elsa.Endurance.Faults;
using Elsa.Endurance.Orders;
using Elsa.Endurance.Scenarios;

namespace Elsa.Endurance;

/// <summary>One run: start a cluster, load it and break it for a while, let the last orders end, and judge what happened.</summary>
internal static class EnduranceRun
{
    /// <param name="settings">What to run.</param>
    /// <param name="stop">Ends the load early. The run is still judged.</param>
    /// <param name="abort">Ends the run at once.</param>
    public static async Task<Verdict> ExecuteAsync(EnduranceSettings settings, CancellationToken stop, CancellationToken abort)
    {
        using var log = new RunLog(settings.Output);
        var findings = new Findings(log);
        log.Write($"Starting PostgreSQL and {settings.Hosts} hosts.");

        // Docker also fetches the image here. A wrong name has to show now, not halfway through the run.
        if (settings.UpgradeTo is { } newer) await Command.RunAsync("docker", "run", "--rm", "--entrypoint", "true", newer);
        await using var postgres = await PostgresServer.StartAsync(settings.PostgresImage, settings.SharedDatabase);
        await using var cluster = new ElsaCluster(settings, postgres);
        var database = new EngineDatabase(postgres, findings);
        var faults = new FaultInjector(cluster, postgres, database, settings, log, findings);
        await cluster.StartAsync(stop);

        Scenario[] scenarios =
        [
            new Checkout(), new Approval(database), new Shipment(), new Reminder(), new Tally(), new Retry(), new Cancellation(), new Singleton(), new Heartbeat(), new Release()
        ];
        var orders = new OrderBook();
        await using var receiver = await EffectReceiver.StartAsync(orders, scenarios, findings);
        foreach (var scenario in scenarios) await scenario.PublishAsync(cluster.Client, receiver.Address, stop);

        var checks = new OrderChecks(orders, scenarios, settings, findings);
        using var resources = new ResourceMonitor(cluster, postgres, orders, settings, findings);
        var report = new Report(settings, checks, faults, resources, findings);

        using var ended = CancellationTokenSource.CreateLinkedTokenSource(abort);
        using var stopLoad = CancellationTokenSource.CreateLinkedTokenSource(stop);
        stopLoad.CancelAfter(settings.Duration);
        var longestRun = settings.LostAfter + scenarios.Max(scenario => scenario.PlannedWait);
        var watching = WatchAsync();

        log.Write($"Load and faults for {settings.Duration}, seed {settings.Seed}.");
        var load = new Load(scenarios, orders, cluster.Client, settings.Rate, findings).RunAsync(stopLoad.Token, ended.Token);
        await faults.RunAsync(stopLoad.Token, abort).WaitAsync(abort);
        await load;

        log.Write("Load and faults stopped. Waiting for the last orders.");
        var loadEndedAt = DateTimeOffset.UtcNow;
        while (orders.Open.Any(order => order.OpenedAt < loadEndedAt)) await Task.Delay(TimeSpan.FromSeconds(1), abort);
        await faults.CheckHostsAsync(abort);
        await ended.CancelAsync();
        await watching;
        if (!stop.IsCancellationRequested) checks.CheckAmountOfWork();
        resources.FindGrowth();
        await database.FindUnhealthyRunsAsync(longestRun, abort);
        await database.FindLeftoversAsync(abort);

        var kinds = findings.All.Select(finding => finding.Kind).Distinct().ToArray();
        var verdict = kinds is [] ? Verdict.Passed : kinds is [Findings.TestFailed] ? Verdict.NotJudged : Verdict.Failed;
        report.Write(verdict.ToString());
        log.Write($"{verdict}. See {Path.GetFullPath(Path.Combine(settings.Output, "report.md"))}.");
        return verdict;

        // One loop for everything that looks at the run, so no two checks use the same collection at once.
        async Task WatchAsync()
        {
            for (var round = 1; ; round++)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ended.Token);
                    checks.CheckOpenOrders();
                    if (round % 3 == 0)
                    {
                        await resources.MeasureAsync(ended.Token);
                        await database.FindUnhealthyRunsAsync(longestRun, ended.Token);
                    }

                    if (round % 12 == 0) report.Write("Running");
                }
                catch (OperationCanceledException) when (ended.IsCancellationRequested) { return; }
                catch (Exception failed) { findings.Add(Findings.TestFailed, failed.GetType().Name, failed.ToString()); }
            }
        }
    }
}
