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
        using var resources = new ResourceMonitor(cluster, orders, database, settings, findings);
        var report = new Report(settings, checks, faults, resources, findings);
        var longestRun = settings.LostAfter + scenarios.Max(scenario => scenario.PlannedWait);

        using var ended = new CancellationTokenSource();
        using var stopLoad = CancellationTokenSource.CreateLinkedTokenSource(stop);
        stopLoad.CancelAfter(settings.Duration);
        Task[] watching = [checks.RunAsync(ended.Token), resources.RunAsync(ended.Token), report.RunAsync(ended.Token), WatchRunsAsync(database, longestRun, ended.Token)];

        log.Write($"Load and faults for {settings.Duration}, seed {settings.Seed}.");
        var load = new Load(scenarios, orders, cluster.Client, settings.Rate, findings).RunAsync(stopLoad.Token, ended.Token);
        await faults.RunAsync(settings.Faults, stopLoad.Token);
        await load;

        log.Write("Load and faults stopped. Waiting for the last orders.");
        while (orders.Open.Any(order => !order.Scenario.StartsItself)) await Task.Delay(TimeSpan.FromSeconds(1), abort);
        await database.FindLeftoversAsync(abort);
        resources.FindGrowth();

        await ended.CancelAsync();
        try { await Task.WhenAll(watching); }
        catch (OperationCanceledException) { }

        var passed = !findings.All.Any();
        report.Write(passed ? "passed" : "failed");
        log.Write($"{(passed ? "Passed" : "Failed")}. See {Path.GetFullPath(Path.Combine(settings.Output, "report.md"))}.");
        return passed;
    }

    private static async Task WatchRunsAsync(EngineDatabase database, TimeSpan longestRun, CancellationToken cancellationToken)
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            await database.FindUnhealthyRunsAsync(longestRun, cancellationToken);
        }
    }
}
