using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;
using Elsa.Endurance.Scenarios;

namespace Elsa.Endurance.Checks;

/// <summary>What became of the orders of one scenario.</summary>
internal sealed class ScenarioResult
{
    public int Complete { get; set; }
    public int Refused { get; set; }
    public int NeverStarted { get; set; }
    public int Lost { get; set; }

    /// <summary>Effects that arrived more than once under the same key, which Elsa allows after a fault.</summary>
    public int RepeatedEffects { get; set; }

    /// <summary>How long each complete order took, from the first request until its last effect.</summary>
    public List<TimeSpan> Durations { get; } = [];
}

/// <summary>Judges every order by what the outside world saw, and closes it.</summary>
internal sealed class OrderChecks(OrderBook orders, IReadOnlyCollection<Scenario> scenarios, EnduranceSettings settings, Findings findings)
{
    public IReadOnlyDictionary<Scenario, ScenarioResult> Results { get; } = scenarios.ToDictionary(scenario => scenario, _ => new ScenarioResult());

    /// <summary>Judges the orders that are ready for it. The run calls this every few seconds.</summary>
    public void CheckOpenOrders()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var scenario in scenarios)
            if (scenario.CheckProgress([.. orders.Open.Where(order => order.Scenario == scenario)], now) is { } problem) findings.Add("scenario stands still", scenario.Name, problem);

        // In the order in which they came, because some checks compare an order with an earlier one.
        foreach (var order in orders.Open.OrderBy(order => order.Number)) Check(order, now);
    }

    /// <summary>A run proves something only if most of the work was really done. The run calls this when all orders are closed.</summary>
    public void CheckAmountOfWork()
    {
        // A start that may be refused is, if an earlier attempt got no clear answer, counted as one that never started.
        foreach (var (scenario, result) in Results.Where(result => result.Value.Complete <= (result.Key.MayBeRefused ? 0 : result.Value.NeverStarted)))
            findings.Add("hardly any work", scenario.Name, $"{result.Complete} orders were completed, and {result.NeverStarted} never started.");
    }

    private void Check(Order order, DateTimeOffset now)
    {
        var effects = order.Effects;
        var result = Results[order.Scenario];
        var steps = order.Scenario.Steps(order);
        if (order.Start is not null and not Answer.Refused && steps.All(step => effects.Any(effect => effect.Step == step)))
        {
            var completedAt = steps.Max(step => order[step]!.FirstSeen);
            var isRepeating = now - effects.Max(effect => effect.LastSeen) < settings.SlowAfter + order.Scenario.PlannedWait;
            if (isRepeating && now - completedAt < settings.LostAfter + order.Scenario.PlannedWait) return;

            effects = orders.Close(order);
            if (isRepeating) findings.Add("repeats without end", order.Id, History(order, effects));
            result.Complete++;
            result.Durations.Add(completedAt - order.OpenedAt);
            CheckComplete(order, effects, steps);
            if (completedAt - order.OpenedAt > settings.SlowAfter + order.Scenario.PlannedWait) findings.Add("slow order", order.Id, History(order, effects));
        }
        else
        {
            var limit = order.Start is Answer.Refused || order.Start is Answer.Unknown && effects.Count == 0 ? settings.SlowAfter : settings.LostAfter;
            if (now - order.OpenedAt < limit + order.Scenario.PlannedWait) return;
            effects = orders.Close(order);
            CheckIncomplete(order, effects, result);
        }

        var repeated = effects.Sum(effect => effect.Deliveries - 1);
        if (repeated > 0 && settings is { Faults: EnduranceSettings.NoFaults, UpgradeTo: null }) findings.Add("repeated without a fault", order.Id, History(order, effects));
        result.RepeatedEffects += repeated;
    }

    private void CheckComplete(Order order, IReadOnlyList<Effect> effects, IReadOnlyCollection<string> steps)
    {
        foreach (var step in effects.GroupBy(effect => effect.Step))
        {
            if (!steps.Contains(step.Key)) findings.Add("step that should not run", order.Id, $"Step '{step.Key}'.");
            if (step.Count() > 1) findings.Add("step done twice", order.Id, $"Step '{step.Key}' has {step.Count()} effects: {string.Join(", ", step.Select(effect => effect.Key))}.");
        }

        foreach (var effect in effects.Where(effect => effect.ContentChanged))
            findings.Add("changed effect", order.Id, $"Step '{effect.Step}' was sent again with other content under key {effect.Key}.");
        foreach (var problem in order.Scenario.Check(order))
            findings.Add("wrong result", order.Id, problem);
    }

    private void CheckIncomplete(Order order, IReadOnlyList<Effect> effects, ScenarioResult result)
    {
        switch (order.Start)
        {
            case Answer.Refused:
                result.Refused++;
                if (!order.Scenario.MayBeRefused) findings.Add("wrong refusal", order.Id, "Nothing excludes this start.");
                if (effects.Count > 0) findings.Add("refused but started", order.Id, History(order, effects));
                break;
            case Answer.Unknown when effects.Count == 0:
                result.NeverStarted++;
                break;
            default:
                result.Lost++;
                findings.Add("lost order", order.Id, History(order, effects));
                break;
        }
    }

    private static string History(Order order, IReadOnlyList<Effect> effects) =>
        $"Start at {order.OpenedAt:HH:mm:ss}: {order.Start?.ToString() ?? "no answer"}. Effects: {string.Join(", ", effects.Select(effect => $"{effect.Step} at {effect.FirstSeen:HH:mm:ss}{(effect.Deliveries > 1 ? $" ({effect.Deliveries} times)" : "")}"))}.";
}
