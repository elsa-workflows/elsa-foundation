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
    /// <returns>Whether every promise was kept.</returns>
    public static async Task<bool> ExecuteAsync(EnduranceSettings settings, CancellationToken stop, CancellationToken abort)
    {
        using var log = new RunLog(settings.Output);
        var findings = new Findings(log);
        log.Write($"Starting PostgreSQL and {settings.Hosts} hosts.");
        await using var postgres = await PostgresServer.StartAsync(settings.PostgresImage, settings.SharedDatabase);
        await using var cluster = new ElsaCluster(settings, postgres);
        await cluster.StartAsync(stop);

        var database = new EngineDatabase(postgres, findings);
        Scenario[] scenarios =
        [
            new Checkout(), new Approval(database), new Shipment(), new Reminder(), new Tally(), new Retry(), new Cancellation(), new Singleton(), new Heartbeat()
        ];
        var orders = new OrderBook();
        await using var receiver = await EffectReceiver.StartAsync(orders, scenarios, findings);
        foreach (var scenario in scenarios) await scenario.PublishAsync(cluster.Client, receiver.Address);

        var checks = new OrderChecks(orders, scenarios, settings, findings);
        var faults = new FaultInjector(cluster, postgres, settings.Seed, log, findings);
        using var resources = new ResourceMonitor(cluster, postgres, orders, settings, findings);
        var report = new Report(settings, checks, faults, resources, findings);

        using var ended = CancellationTokenSource.CreateLinkedTokenSource(abort);
        using var stopLoad = CancellationTokenSource.CreateLinkedTokenSource(stop);
        stopLoad.CancelAfter(settings.Duration);
        var watching = WatchAsync();

        log.Write($"Load and faults for {settings.Duration}, seed {settings.Seed}.");
        var load = new Load(scenarios, orders, cluster.Client, settings.Rate, findings).RunAsync(stopLoad.Token, ended.Token);
        await faults.RunAsync(settings.Faults, stopLoad.Token, abort).WaitAsync(abort);
        await load;

        log.Write("Load and faults stopped. Waiting for the last orders.");
        while (orders.Open.Any(order => !order.Scenario.StartsItself)) await Task.Delay(TimeSpan.FromSeconds(1), abort);
        await ended.CancelAsync();
        await watching;
        checks.CheckAmountOfWork();
        resources.FindGrowth();
        await database.FindLeftoversAsync(abort);

        var passed = !findings.All.Any();
        report.Write(passed ? "passed" : "failed");
        log.Write($"{(passed ? "Passed" : "Failed")}. See {Path.GetFullPath(Path.Combine(settings.Output, "report.md"))}.");
        return passed;

        // One loop for everything that looks at the run, so no two checks use the same collection at once.
        async Task WatchAsync()
        {
            var longestRun = settings.LostAfter + scenarios.Max(scenario => scenario.PlannedWait);
            for (var round = 1; ; round++)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ended.Token);
                    checks.CheckOpenOrders();
                    if (round % 3 == 0)
                    {
                        await resources.MeasureAsync(ended.Token);
                        await database.FindIdleHostsAsync(settings.Hosts, ended.Token);
                        await database.FindUnhealthyRunsAsync(longestRun, ended.Token);
                    }

                    if (round % 12 == 0) report.Write("running");
                }
                catch (OperationCanceledException) when (ended.IsCancellationRequested) { return; }
                catch (Exception failed) { findings.Add(Findings.TestFailed, failed.GetType().Name, failed.ToString()); }
            }
        }
    }
}
