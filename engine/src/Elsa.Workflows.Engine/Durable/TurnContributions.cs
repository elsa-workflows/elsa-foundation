using System.Collections.Immutable;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>Data captured by one actor invocation, in call order. Each data type has its own one-based ordinal.</summary>
internal sealed class TurnContributions
{
    private readonly string _instance;
    private readonly long _creation;
    private readonly long _revision;

    private TurnContributions(InstanceRow row, ImmutableArray<Entry> entries)
    {
        (_instance, _creation, _revision) = (row.Id, row.Creation, row.Revision);
        ActorType = row.Model;
        Entries = entries;
    }

    internal bool Matches(TurnCommit turn) =>
        turn is { Delete: false, Row: { Retired: false } row } &&
        turn.Instance == _instance && row.Id == _instance && row.Creation == _creation &&
        row.Revision == _revision && row.Model == ActorType;

    internal string ActorType { get; }
    internal ImmutableArray<Entry> Entries { get; }
    internal readonly record struct Entry(object Data, int Ordinal);

    // The adapter checks the declaration and snapshots mutable data before handing it to this buffer.
    internal sealed class Builder
    {
        private readonly Dictionary<Type, int> _ordinals = [];
        private readonly ImmutableArray<Entry>.Builder _entries = ImmutableArray.CreateBuilder<Entry>();
        private bool _sealed;

        internal void Add(object snapshot)
        {
            if (_sealed) throw new InvalidOperationException("The contribution buffer is sealed.");
            var type = snapshot.GetType();
            var ordinal = _ordinals.GetValueOrDefault(type) + 1;
            _ordinals[type] = ordinal;
            _entries.Add(new(snapshot, ordinal));
        }

        internal TurnContributions Seal(InstanceRow row)
        {
            if (_sealed || _entries.Count == 0) throw new InvalidOperationException("A contribution buffer must contain new data.");
            _sealed = true;
            return new(row, _entries.DrainToImmutable());
        }
    }
}
