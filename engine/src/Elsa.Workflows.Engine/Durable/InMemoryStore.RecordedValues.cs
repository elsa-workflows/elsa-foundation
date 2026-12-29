using System.Collections.Immutable;
using Elsa.Actors.Addressing;
using Elsa.Actors.Core;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Durable;

internal sealed partial class InMemoryStore
{
    internal sealed record RecordedValue(ActorContributionContext Context, ActorRecordedValueKind Kind, string Key,
        string ActivityExecution, ActorRecordedValueStatus Status, int Size, ImmutableArray<byte>? Payload, long? ExpiresAt);

    internal sealed record RecordedOutput(ActorContributionContext Context, string Names, ImmutableArray<byte>? Value);

    private readonly Dictionary<string, ContributionBindings> _contributionBindings = new(StringComparer.Ordinal);
    private readonly Dictionary<CreationAddress, List<RecordedValue>> _recordedValues = [];
    private readonly Dictionary<CreationAddress, RecordedOutput> _recordedOutputs = [];

    // Owners can be replaced while their store survives. They must agree on the declaration for an actor key.
    internal void BindContributions(Elsa.Actors.Core.IActorType actor, ContributionRules? declaration)
    {
        // Each mapper requires its own snapshot rule, even for the first owner of a fresh store.
        List<ContributionMapper> mappers = [];
        if (declaration?.Uses(WorkflowContributions.Value) == true)
            mappers.Add(ContributionMapper.For<ActorValueRecord, RecordedValue>(actor.Type, declaration, new RecordedValueMapper()));
        if (declaration?.Uses(WorkflowContributions.Output) == true)
            mappers.Add(ContributionMapper.For<WorkflowOutputProjection, RecordedOutput>(actor.Type, declaration, new WorkflowOutputMapper()));
        var bindings = new ContributionBindings([actor], mappers);
        lock (_gate)
        {
            if (!_contributionBindings.TryAdd(actor.Type, bindings) && !_contributionBindings[actor.Type].SameDeclarations(bindings))
                throw new NotSupportedException($"Actor '{actor.Type}' changed its contribution declaration.");
        }
    }

    internal RecordedOutput? RecordedOutputFor(CreationAddress address)
    {
        lock (_gate) return _recordedOutputs.GetValueOrDefault(address);
    }

    internal ImmutableArray<RecordedValue> RecordedValuesFor(CreationAddress address)
    {
        lock (_gate) return _recordedValues.TryGetValue(address, out var values) ? [.. values] : [];
    }

    private sealed class RecordedRows
    {
        internal readonly List<RecordedValue> Values = [];
        internal RecordedOutput? Output;
    }

    private RecordedRows PrepareRecordedRows(TurnContributions contributions, InstanceRow row,
        InstanceRow? previous, ReferenceBinding? identity, long now)
    {
        if (identity is null || _contributionBindings.GetValueOrDefault(row.Model) is not { } bindings ||
            !bindings.Supports(contributions) || row.Revision <= 0 ||
            previous is { Retired: false } && row.Revision <= previous.Revision)
            throw new StoreException(Failure.Definite, "Contributions require the registered actor and a new checkpoint revision.");

        var staged = new RecordedRows();
        bindings.Stage(contributions, identity.Tenant, identity.Reference, row.Revision, now, item =>
        {
            if (item is RecordedValue value) staged.Values.Add(value);
            else if (item is RecordedOutput output && staged.Output is null && previous is not { Retired: false, Status: not InstanceStatus.Running } &&
                !_recordedOutputs.ContainsKey(new(row.Id, row.Creation)))
                staged.Output = output;
            else throw new StoreException(Failure.Definite, "Unexpected or repeated workflow output.");
        });
        return staged;
    }

    private sealed class WorkflowOutputMapper : IActorContributionMapper<WorkflowOutputProjection>
    {
        public void Map(WorkflowOutputProjection output, ActorContributionContext context, IActorRowStager rows) =>
            rows.Stage(new RecordedOutput(context, output.Names, output.Value is null ? null : [.. output.Value]));
    }

    private sealed class RecordedValueMapper : IActorContributionMapper<ActorValueRecord>
    {
        public void Map(ActorValueRecord value, ActorContributionContext context, IActorRowStager rows) =>
            rows.Stage(new RecordedValue(context, value.Kind, value.Key, value.ActivityExecution, value.Status, value.Size,
                value.Payload is null ? null : [.. value.Payload],
                value is { Payload: not null, RetentionMilliseconds: { } retention } ? checked(context.RecordedAt + retention) : null));
    }
}
