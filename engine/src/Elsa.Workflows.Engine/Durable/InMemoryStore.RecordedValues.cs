using System.Collections.Immutable;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Durable;

internal sealed partial class InMemoryStore
{
    internal sealed record RecordedValue(ActorContributionContext Context, ActorRecordedValueKind Kind, string Key,
        string ActivityExecution, ActorRecordedValueStatus Status, int Size, ImmutableArray<byte>? Payload, long? ExpiresAt);

    private readonly Dictionary<string, ContributionBindings?> _contributionBindings = new(StringComparer.Ordinal);
    private readonly Dictionary<CreationAddress, List<RecordedValue>> _recordedValues = [];

    // Owners can be replaced while their store survives. They must agree on the declaration for an actor key.
    internal void BindContributions(Elsa.Actors.Core.IActorType actor)
    {
        var bindings = actor is IActorContributions
            ? new ContributionBindings([actor], [ContributionMapper.For<ActorValueRecord, RecordedValue>(actor.Type, new RecordedValueMapper())])
            : null;
        lock (_gate)
        {
            if (!_contributionBindings.TryAdd(actor.Type, bindings) && (_contributionBindings[actor.Type] is null) != (bindings is null))
                throw new NotSupportedException($"Actor '{actor.Type}' changed its contribution declaration.");
        }
    }

    internal ImmutableArray<RecordedValue> RecordedValuesFor(CreationAddress address)
    {
        lock (_gate) return _recordedValues.TryGetValue(address, out var values) ? [.. values] : [];
    }

    private List<RecordedValue> PrepareRecordedValues(TurnContributions contributions, InstanceRow row,
        InstanceRow? previous, ReferenceBinding? inlineRoot, long now)
    {
        var identity = inlineRoot ?? _referenceBirths.GetValueOrDefault(new(row.Id, row.Creation));
        if (identity is null || _contributionBindings.GetValueOrDefault(row.Model) is not { } bindings ||
            !bindings.Supports(contributions) || row.Revision <= 0 ||
            previous is { Retired: false } && (previous.Model != row.Model || row.Revision <= previous.Revision))
            throw new StoreException(Failure.Definite, "Contributions require the registered actor and a new checkpoint revision.");

        List<RecordedValue> staged = new(contributions.Entries.Length);
        bindings.Stage(contributions, identity.Tenant, identity.Reference, row.Revision, now, value => staged.Add((RecordedValue)value));
        return staged;
    }

    private sealed class RecordedValueMapper : IActorContributionMapper<ActorValueRecord>
    {
        public void Map(ActorValueRecord value, ActorContributionContext context, IActorRowStager rows) =>
            rows.Stage(new RecordedValue(context, value.Kind, value.Key, value.ActivityExecution, value.Status, value.Size,
                value.Payload is null ? null : [.. value.Payload],
                value is { Payload: not null, RetentionMilliseconds: { } retention } ? checked(context.RecordedAt + retention) : null));
    }
}
