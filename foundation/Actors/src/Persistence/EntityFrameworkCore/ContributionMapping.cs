using Elsa.Actors.Core;
using Elsa.Actors.Durable;

namespace Elsa.Actors.Persistence.EntityFrameworkCore;

/// <summary>A provider mapping for one supported contribution type. Only a declaring actor receives it.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class ContributionMapping
{
    private readonly Func<string, ContributionRules, ContributionMapper> _bind;

    private ContributionMapping(ContributionRule rule, Func<string, ContributionRules, ContributionMapper> bind) =>
        (Rule, _bind) = (rule, bind);

    internal ContributionRule Rule { get; }

    /// <summary>Pair the host's snapshot rule with the mapper and its permitted EF row.</summary>
    public static ContributionMapping For<T, TRow>(ContributionRule rule, IActorContributionMapper<T> mapper)
        where T : notnull where TRow : class
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(mapper);
        if (rule.Data != typeof(T)) throw new ArgumentException("The snapshot and mapper must accept the same type.", nameof(rule));
        return new(rule, (key, rules) => ContributionMapper.For<T, TRow>(key, rules, mapper));
    }

    internal static ContributionBindings Bind(Core.IActorType primary, Core.IActorType? auxiliary,
        IReadOnlyList<ContributionMapping> mappings)
    {
        var supported = mappings.Select(m => m.Rule).ToArray();
        var (main, other) = ActorAdapter.RequireRootActors(primary, auxiliary, supported);
        Core.IActorType[] actors = auxiliary is null ? [primary] : [primary, auxiliary];
        return new(actors, Selected(primary.Type, main).Concat(Selected(auxiliary?.Type, other)));

        IEnumerable<ContributionMapper> Selected(string? actor, ContributionRules? rules)
        {
            if (actor is null || rules is null) yield break;
            foreach (var mapping in mappings)
                if (rules.Uses(mapping.Rule)) yield return mapping._bind(actor, rules);
        }
    }
}
