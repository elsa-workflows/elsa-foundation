using Elsa.Actors.Core;
using ActorType = Elsa.Actors.Core.IActorType;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>The selected provider's mappers for one owner. Turn data never carries a mapper or a store handle.</summary>
internal sealed class ContributionBindings
{
    private readonly Dictionary<(string Actor, Type Data), ContributionMapper> _mappers = [];

    internal ContributionBindings(IEnumerable<ActorType> actors, IEnumerable<ContributionMapper> mappers)
    {
        var required = new HashSet<(string Actor, Type Data)>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var actor in actors)
        {
            if (string.IsNullOrWhiteSpace(actor.Type) || !keys.Add(actor.Type))
                throw new ArgumentException("Each actor must have a distinct key.", nameof(actors));
            if (actor is not IActorContributions declaration) continue;
            if (declaration.ContributionTypes is not { Count: > 0 } types)
                throw new NotSupportedException($"Actor '{actor.Type}' declared no contribution types.");
            foreach (var type in types)
                if (type is null || !required.Add((actor.Type, type)))
                    throw new NotSupportedException($"Actor '{actor.Type}' requires distinct contribution types.");
        }

        foreach (var mapper in mappers)
        {
            var key = (mapper.Actor, mapper.Data);
            if (!required.Remove(key))
                throw new NotSupportedException($"Unexpected or duplicate mapper for '{mapper.Actor}' and '{mapper.Data}'.");
            _mappers.Add(key, mapper);
        }
        if (required.Count != 0)
        {
            var (actor, type) = required.First();
            throw new NotSupportedException($"No mapper for '{actor}' and '{type}'.");
        }
    }

    internal bool SameDeclarations(ContributionBindings other) =>
        _mappers.Count == other._mappers.Count &&
        _mappers.All(pair => other._mappers.TryGetValue(pair.Key, out var mapper) && pair.Value.SameMapping(mapper));

    internal bool Supports(TurnContributions contributions) =>
        contributions.Entries.All(entry => Find(contributions.ActorType, entry) is not null);

    private ContributionMapper? Find(string actor, TurnContributions.Entry entry) =>
        _mappers.TryGetValue((actor, entry.Data.GetType()), out var mapper) && mapper.RuleId == entry.RuleId ? mapper : null;

    internal void Stage(TurnContributions contributions, string tenant, string reference, long revision, long fencedAt, Action<object> stage)
    {
        foreach (var entry in contributions.Entries)
        {
            var mapper = Find(contributions.ActorType, entry)
                ?? throw new InvalidOperationException("The contribution does not match the registered snapshot rule.");
            mapper.Map(entry.Data, new(tenant, reference, revision, fencedAt, entry.Ordinal), stage);
        }
    }
}

/// <summary>Pairs the exact input and output types of a provider registration.</summary>
internal abstract class ContributionMapper
{
    private ContributionMapper(string actor, Type data, Type row, object ruleId, object mapper) =>
        (Actor, Data, _row, RuleId, _mapper) = (actor, data, row, ruleId, mapper);

    internal object RuleId { get; }
    internal string Actor { get; }
    internal Type Data { get; }
    private readonly Type _row;
    private readonly object _mapper;

    internal bool SameMapping(ContributionMapper other) =>
        RuleId == other.RuleId && _row == other._row && ReferenceEquals(_mapper, other._mapper);

    internal static ContributionMapper For<T, TRow>(string actor, ContributionRules rules, IActorContributionMapper<T> mapper)
        where T : notnull where TRow : notnull =>
        new Typed<T>(actor, mapper ?? throw new ArgumentNullException(nameof(mapper)), typeof(TRow), rules.RuleId<T>());

    internal void Map(object data, ActorContributionContext context, Action<object> stage)
    {
        var rows = new ActorRowStager(_row, stage);
        try
        {
            MapCore(data, context, rows);
            if (!rows.HasStaged) throw new InvalidOperationException("Each contribution must stage at least one row.");
        }
        finally { rows.Close(); }
    }

    private protected abstract void MapCore(object data, ActorContributionContext context, IActorRowStager rows);

    private sealed class Typed<T>(string actor, IActorContributionMapper<T> mapper, Type row, object ruleId)
        : ContributionMapper(actor, typeof(T), row, ruleId, mapper) where T : notnull
    {
        private protected override void MapCore(object data, ActorContributionContext context, IActorRowStager rows) =>
            mapper.Map((T)data, context, rows);
    }
}

/// <summary>Restricts one synchronous provider call to its registered row types and calling thread.</summary>
internal sealed class ActorRowStager(Type rowType, Action<object> stage, Type? otherRowType = null) : IActorRowStager
{
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private Action<object>? _stage = stage;
    internal bool HasStaged { get; private set; }

    public void Stage<TRow>(TRow row) where TRow : notnull
    {
        if (Environment.CurrentManagedThreadId != _thread || _stage is not { } write)
            throw new InvalidOperationException("Rows can only be staged during the mapper or projector call.");
        ArgumentNullException.ThrowIfNull(row);
        if ((typeof(TRow) != rowType && typeof(TRow) != otherRowType) || row.GetType() != typeof(TRow))
            throw new InvalidOperationException("The row must have the exact registered type.");
        write(row);
        HasStaged = true;
    }

    internal void Close() => _stage = null;
}
