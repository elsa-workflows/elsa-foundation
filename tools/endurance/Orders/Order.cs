using Elsa.Endurance.Cluster;
using Elsa.Endurance.Scenarios;

namespace Elsa.Endurance.Orders;

/// <summary>One piece of work that a scenario gives to the cluster, with everything the outside world saw of it.</summary>
internal sealed class Order(string id, int number, Scenario scenario)
{
    private readonly List<Effect> _effects = [];
    private bool _closed;

    public string Id => id;
    public int Number => number;
    public Scenario Scenario => scenario;
    public DateTimeOffset OpenedAt { get; } = DateTimeOffset.UtcNow;

    /// <summary>What the cluster answered to the start, or null as long as the scenario is still asking.</summary>
    public Answer? Start { get; set; }

    /// <summary>Whether the cluster confirmed that it cancelled the run.</summary>
    public bool IsCancelled { get; set; }

    public IReadOnlyList<Effect> Effects
    {
        get { lock (_effects) return [.. _effects]; }
    }

    /// <summary>The first effect of a step, or null when it did not happen yet.</summary>
    public Effect? this[string step] => Effects.FirstOrDefault(effect => effect.Step == step);

    /// <summary>Records a request, and returns the same effect again when its key was seen before.</summary>
    /// <returns>Null when the order is closed.</returns>
    public Effect? Receive(string step, string key, string content)
    {
        lock (_effects)
        {
            if (_closed) return null;
            if (_effects.Find(effect => effect.Key == key) is { } known)
            {
                known.Deliveries++;
                known.LastSeen = DateTimeOffset.UtcNow;
                known.ContentChanged |= known.Content != content || known.Step != step;
                return known;
            }

            var effect = new Effect(step, key, content, $"receipt-{Guid.CreateVersion7():N}", scenario.Accepts(this, step), DateTimeOffset.UtcNow);
            _effects.Add(effect);
            return effect;
        }
    }

    /// <summary>Ends the order. From then on its effects don't change anymore.</summary>
    public IReadOnlyList<Effect> Close()
    {
        lock (_effects) _closed = true;
        return Effects;
    }
}
