namespace Elsa.Actors.Durable;

/// <summary>The host selects one snapshot rule for each type declared by an actor, before its first turn.</summary>
internal sealed class ContributionRules
{
    private readonly Dictionary<Type, ContributionRule> _selected = [];

    internal static ContributionRules? For(Elsa.Actors.Core.IActorType actor, ReadOnlySpan<ContributionRule> supported) =>
        actor is Elsa.Actors.Core.IActorContributions declaration
            ? new(actor.Type, declaration.ContributionTypes, supported)
            : null;

    internal ContributionRules(string actor, IReadOnlyList<Type> types, params ReadOnlySpan<ContributionRule> supported)
    {
        if (types is not { Count: > 0 })
            throw new NotSupportedException($"Actor '{actor}' declared no contribution types.");
        foreach (var type in types)
        {
            ContributionRule? selected = null;
            foreach (var rule in supported)
            {
                if (rule.Data != type) continue;
                if (selected is not null)
                    throw new NotSupportedException($"Actor '{actor}' has multiple contribution rules for '{type}'.");
                selected = rule;
            }
            if (selected is null || !_selected.TryAdd(type, selected))
                throw new NotSupportedException($"Actor '{actor}' requires distinct, supported contribution types.");
        }
    }

    // A turn selects one declaration. Two owners can select the same host rules independently.
    internal object DeclarationId { get; } = new();
    internal object RuleId<T>() => _selected[typeof(T)].Id;
    internal bool Accepts<T>() => _selected.ContainsKey(typeof(T));
    internal bool Uses(ContributionRule rule) => ReferenceEquals(_selected.GetValueOrDefault(rule.Data), rule);

    internal (object Snapshot, bool OnFinish, object RuleId) Capture<T>(T data) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.GetType() != typeof(T) || !_selected.TryGetValue(typeof(T), out var rule))
            throw new InvalidOperationException("This actor did not declare that contribution type.");
        var snapshot = rule.Copy(data);
        if (snapshot?.GetType() != typeof(T))
            throw new InvalidOperationException("A contribution snapshot must have the exact declared type.");
        return (snapshot, rule.OnFinish, rule.Id);
    }
}

/// <summary>Host policy for one data type. Only the captured data travels with the commit.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class ContributionRule
{
    private ContributionRule(Type data, Func<object, object> copy, bool onFinish) =>
        (Data, Copy, OnFinish) = (data, copy, onFinish);

    // A process-local identity, with no reference back to the snapshot delegate.
    internal object Id { get; } = new();
    internal Type Data { get; }
    internal Func<object, object> Copy { get; }
    internal bool OnFinish { get; }

    /// <summary>Copies the declared value during the turn. An on-finish rule projects an already durable completion.</summary>
    public static ContributionRule For<T>(Func<T, T> copy, bool onFinish = false) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(copy);
        return new(typeof(T), data => copy((T)data), onFinish);
    }

    /// <summary>Checks actor declarations and supported rules before a host starts its owners.</summary>
    public static void Validate(Elsa.Actors.Core.IActorType primary, Elsa.Actors.Core.IActorType? auxiliary, ReadOnlySpan<ContributionRule> supported) =>
        ActorAdapter.RequireRootActors(primary, auxiliary, supported);
}
