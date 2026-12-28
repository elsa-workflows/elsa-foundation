using System.Collections.Immutable;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>Data captured by one actor invocation, in call order. Each data type has its own one-based ordinal.</summary>
internal sealed class TurnContributions
{
    private readonly string _instance;
    private readonly long _creation;
    private readonly long _revision;
    private readonly bool _requiresFinish;

    private TurnContributions(InstanceRow row, ImmutableArray<Entry> entries, bool requiresFinish)
    {
        (_instance, _creation, _revision) = (row.Id, row.Creation, row.Revision);
        _requiresFinish = requiresFinish;
        ActorType = row.Model;
        Entries = entries;
    }

    internal bool Matches(TurnCommit turn) =>
        turn is { Delete: false, Row: { Retired: false } row } &&
        turn.Instance == _instance && row.Id == _instance && row.Creation == _creation &&
        row.Revision == _revision && row.Model == ActorType &&
        (!_requiresFinish || row.Status == InstanceStatus.Finished && !turn.OpensPark && turn.FoundationRootOperator is null);

    internal string ActorType { get; }
    internal ImmutableArray<Entry> Entries { get; }
    internal readonly record struct Entry(object Data, int Ordinal, object RuleId);

    // The actor cannot choose whether a particular data type requires a checkpoint.
    internal sealed class Builder
    {
        private readonly Dictionary<Type, int> _ordinals = [];
        private readonly ImmutableArray<Entry>.Builder _entries = ImmutableArray.CreateBuilder<Entry>();
        private object? _declarationId;
        private bool _sealed;
        private bool _requiresFinish;
        internal bool RequiresCheckpoint { get; private set; }

        internal void ValidateCompletion(bool finished)
        {
            if (_requiresFinish && !finished)
                throw new InvalidOperationException("A terminal contribution requires a new successful completion.");
        }

        internal void Add<T>(ContributionRules rules, T data) where T : notnull
        {
            if (_sealed) throw new InvalidOperationException("The contribution buffer is sealed.");
            if (_declarationId is not null && _declarationId != rules.DeclarationId)
                throw new InvalidOperationException("A turn cannot change its contribution declaration.");
            var (snapshot, onFinishedCheckpoint, ruleId) = rules.Capture(data);
            var type = snapshot.GetType();
            var ordinal = _ordinals.GetValueOrDefault(type) + 1;
            if (onFinishedCheckpoint && ordinal != 1)
                throw new InvalidOperationException("The turn already contains this terminal contribution.");
            _declarationId = rules.DeclarationId;
            _requiresFinish |= onFinishedCheckpoint;
            RequiresCheckpoint |= !onFinishedCheckpoint;
            _ordinals[type] = ordinal;
            _entries.Add(new(snapshot, ordinal, ruleId));
        }

        internal TurnContributions Seal(InstanceRow row)
        {
            if (_sealed || _entries.Count == 0) throw new InvalidOperationException("A contribution buffer must contain new data.");
            _sealed = true;
            ValidateCompletion(row.Status == InstanceStatus.Finished);
            return new(row, _entries.DrainToImmutable(), _requiresFinish);
        }
    }
}
