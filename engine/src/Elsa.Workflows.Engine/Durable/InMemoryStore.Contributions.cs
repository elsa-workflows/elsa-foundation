using System.Collections.Immutable;
using Elsa.Actors.Addressing;
using Elsa.Actors.Core;
using Elsa.Actors.Storage;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>Immutable provider rows may return themselves. Mutable rows must copy all retained data.</summary>
internal interface IInMemoryContributionRow
{
    IInMemoryContributionRow Snapshot();
}

/// <summary>A provider mapper and the exact snapshot rule its input requires.</summary>
internal sealed class InMemoryContributionMapping
{
    private readonly ContributionRule _rule;
    private readonly Func<string, ContributionRules, ContributionMapper> _bind;

    private InMemoryContributionMapping(ContributionRule rule, Func<string, ContributionRules, ContributionMapper> bind) =>
        (_rule, _bind) = (rule, bind);

    internal static InMemoryContributionMapping For<T, TRow>(ContributionRule rule, IActorContributionMapper<T> mapper)
        where T : notnull where TRow : class, IInMemoryContributionRow
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(mapper);
        if (rule.Data != typeof(T)) throw new ArgumentException("The rule must match the mapper input.", nameof(rule));
        return new(rule, (actor, rules) => ContributionMapper.For<T, TRow>(actor, rules, mapper));
    }

    internal ContributionMapper? Bind(string actor, ContributionRules rules) =>
        rules.Uses(_rule) ? _bind(actor, rules) : null;
}

internal sealed partial class InMemoryStore
{
    private readonly Dictionary<string, ContributionBindings> _contributionBindings = new(StringComparer.Ordinal);
    private readonly Dictionary<CreationAddress, ContributionRows> _contributionRows = [];

    // Owners can be replaced while their store survives. They must agree on each rule and provider mapper.
    internal void BindContributions(Elsa.Actors.Core.IActorType actor, ContributionRules? declaration,
        ReadOnlySpan<InMemoryContributionMapping> mappings)
    {
        List<ContributionMapper> mappers = [];
        if (declaration is not null)
            foreach (var mapping in mappings)
                if (mapping.Bind(actor.Type, declaration) is { } mapper) mappers.Add(mapper);

        var bindings = new ContributionBindings([actor], mappers);
        lock (_gate)
        {
            if (!_contributionBindings.TryAdd(actor.Type, bindings) && !_contributionBindings[actor.Type].SameDeclarations(bindings))
                throw new NotSupportedException($"Actor '{actor.Type}' changed its contribution declaration or mapper.");
        }
    }

    internal ImmutableArray<TRow> ContributionRowsFor<TRow>(CreationAddress address) where TRow : class, IInMemoryContributionRow
    {
        lock (_gate)
        {
            if (!_contributionRows.TryGetValue(address, out var rows)) return [];
            _inContributionCallback = true;
            try { return [.. rows.Items.Where(item => item.GetType() == typeof(TRow)).Select(item => (TRow)Snapshot(item))]; }
            finally { _inContributionCallback = false; }
        }
    }

    private static IInMemoryContributionRow Snapshot(IInMemoryContributionRow item)
    {
        var copy = item.Snapshot();
        if (copy?.GetType() != item.GetType()) throw new InvalidOperationException("A row snapshot must keep the registered type.");
        return copy;
    }

    private sealed class ContributionRows
    {
        internal readonly List<IInMemoryContributionRow> Items = [];
        internal bool HasTerminalContribution;
    }

    private ContributionRows PrepareContributionRows(TurnContributions contributions, InstanceRow row,
        InstanceRow? previous, ReferenceBinding? identity, long now)
    {
        if (identity is null || _contributionBindings.GetValueOrDefault(row.Model) is not { } bindings ||
            !bindings.Supports(contributions) || row.Revision <= 0 ||
            previous is { Retired: false } && row.Revision <= previous.Revision)
            throw new StoreException(Failure.Definite, "Contributions require the registered actor and a new checkpoint revision.");

        if (contributions.RequiresFinish && (previous is { Retired: false, Status: not InstanceStatus.Running } ||
            _contributionRows.GetValueOrDefault(new(row.Id, row.Creation)) is { HasTerminalContribution: true }))
            throw new StoreException(Failure.Definite, "A terminal contribution requires a new successful completion.");

        var staged = new ContributionRows { HasTerminalContribution = contributions.RequiresFinish };
        _inContributionCallback = true;
        try
        {
            bindings.Stage(contributions, identity.Tenant, identity.Reference, row.Revision, now,
                item => staged.Items.Add(Snapshot((IInMemoryContributionRow)item)));
        }
        finally { _inContributionCallback = false; }
        return staged;
    }

    private void PublishContributionRows(CreationAddress address, ContributionRows additions)
    {
        if (_contributionRows.TryAdd(address, additions)) return;
        var rows = _contributionRows[address];
        rows.Items.AddRange(additions.Items);
        rows.HasTerminalContribution |= additions.HasTerminalContribution;
    }
}
