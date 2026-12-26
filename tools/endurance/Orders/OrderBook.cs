using System.Collections.Concurrent;
using Elsa.Endurance.Scenarios;

namespace Elsa.Endurance.Orders;

/// <summary>The open orders. An order leaves the book once it is checked, so a run of days needs no more memory than a run of minutes.</summary>
internal sealed class OrderBook
{
    private readonly ConcurrentDictionary<string, Order> _open = new();
    private int _lastNumber;

    public ICollection<Order> Open => _open.Values;

    public Order Add(Scenario scenario)
    {
        var number = Interlocked.Increment(ref _lastNumber);
        return Add(scenario, $"{scenario.Name}-{number}", number);
    }

    /// <summary>Finds an open order. A run that a timer started has no order yet, so its first effect opens one.</summary>
    public Order? Find(string id, string effectKey, IEnumerable<Scenario> scenarios)
    {
        if (_open.TryGetValue(id, out var order)) return order;
        if (scenarios.FirstOrDefault(scenario => scenario.StartsItself && scenario.Name == id) is not { } timed) return null;

        // An effect key begins with the id of the run.
        return _open.GetOrAdd($"{id}-{effectKey.Split('/')[0]}", key => new Order(key, Interlocked.Increment(ref _lastNumber), timed) { Start = Cluster.Answer.Accepted });
    }

    public void Close(Order order) => _open.TryRemove(order.Id, out _);

    private Order Add(Scenario scenario, string id, int number) => _open[id] = new Order(id, number, scenario);
}
