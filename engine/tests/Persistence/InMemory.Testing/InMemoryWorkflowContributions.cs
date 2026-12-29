using System.Collections.Immutable;
using Elsa.Actors.Addressing;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Persistence.InMemory.Testing;

/// <summary>The reference provider keeps immutable copies of workflow rows with the actor creation.</summary>
internal static class InMemoryWorkflowContributions
{
    internal sealed record RecordedValue(ActorContributionContext Context, ActorRecordedValueKind Kind, string Key,
        string ActivityExecution, ActorRecordedValueStatus Status, int Size, ImmutableArray<byte>? Payload, long? ExpiresAt) : IInMemoryContributionRow
    {
        public IInMemoryContributionRow Snapshot() => this;
    }

    internal sealed record RecordedOutput(ActorContributionContext Context, string Names, ImmutableArray<byte>? Value) : IInMemoryContributionRow
    {
        public IInMemoryContributionRow Snapshot() => this;
    }

    private static readonly InMemoryContributionMapping[] Mappings =
    [
        InMemoryContributionMapping.For<ActorValueRecord, RecordedValue>(WorkflowContributions.Value, new RecordedValueMapper()),
        InMemoryContributionMapping.For<WorkflowOutputProjection, RecordedOutput>(WorkflowContributions.Output, new WorkflowOutputMapper())
    ];

    internal static ReadOnlySpan<InMemoryContributionMapping> Supported => Mappings;

    internal static RecordedOutput? RecordedOutputFor(this InMemoryStore store, CreationAddress address) =>
        store.ContributionRowsFor<RecordedOutput>(address).SingleOrDefault();

    internal static ImmutableArray<RecordedValue> RecordedValuesFor(this InMemoryStore store, CreationAddress address) =>
        store.ContributionRowsFor<RecordedValue>(address);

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
