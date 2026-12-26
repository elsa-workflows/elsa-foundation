using Elsa.Endurance.Checks;
using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;
using Elsa.Endurance.Scenarios;
using Npgsql;

namespace Elsa.Endurance;

/// <summary>Starts orders at a steady rate, whether or not the cluster keeps up, as real callers do.</summary>
internal sealed class Load(IReadOnlyCollection<Scenario> scenarios, OrderBook orders, ElsaClient elsa, double rate, Findings findings)
{
    private readonly Scenario[] _startable = [.. scenarios.Where(scenario => !scenario.StartsItself)];

    /// <param name="stop">Ends the load.</param>
    /// <param name="abandon">Ends the orders that are still being driven.</param>
    public async Task RunAsync(CancellationToken stop, CancellationToken abandon)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1 / rate));
        try
        {
            while (await timer.WaitForNextTickAsync(stop)) _ = DriveAsync(orders.Add(Pick()), abandon);
        }
        catch (OperationCanceledException) { }
    }

    private async Task DriveAsync(Order order, CancellationToken abandon)
    {
        try { await order.Scenario.DriveAsync(order, elsa, abandon); }
        catch (OperationCanceledException) when (abandon.IsCancellationRequested) { }
        catch (PostgresException wrongQuery) { findings.Add(Findings.TestFailed, order.Id, wrongQuery.ToString()); }
        catch (Exception failed) { findings.Add("unexpected answer", order.Id, failed.ToString()); }
    }

    private Scenario Pick()
    {
        var point = Random.Shared.NextDouble() * _startable.Sum(scenario => scenario.Share);
        return _startable.First(scenario => (point -= scenario.Share) < 0);
    }
}
