using System.Collections.Immutable;
using Elsa.Actors.Addressing;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core;
using Elsa.Actors.Durable;
using Elsa.Actors.Testing.InMemory;

namespace Elsa.Workflows.Engine.Persistence.InMemory.Testing;

/// <summary>The reference provider keeps immutable copies of workflow rows with the actor creation.</summary>
internal static class InMemoryWorkflowContributions
{
    internal sealed record RecordedValue(ActorContributionContext Context, ActorRecordedValueKind Kind, string Key,
        string ActivityExecution, ActorRecordedValueStatus Status, int Size, ImmutableArray<byte>? Payload, long? ExpiresAt) : InMemoryRow
    {
        public override InMemoryRow Snapshot() => this;
    }

    internal sealed record RecordedOutput(ActorContributionContext Context, string Names, ImmutableArray<byte>? Value) : InMemoryRow
    {
        public override InMemoryRow Snapshot() => this;
    }

    private static readonly InMemoryMapping[] Mappings =
    [
        InMemoryMapping.For<ActorValueRecord, RecordedValue>(WorkflowContributions.Value, new RecordedValueMapper()),
        InMemoryMapping.For<WorkflowOutputProjection, RecordedOutput>(WorkflowContributions.Output, new WorkflowOutputMapper())
    ];

    internal static ReadOnlySpan<InMemoryMapping> Supported => Mappings;

    internal static RecordedOutput? RecordedOutputFor(this IWorkerStore store, CreationAddress address) =>
        InMemoryMapping.Read<RecordedOutput>(store, address).SingleOrDefault();

    internal static ImmutableArray<RecordedValue> RecordedValuesFor(this IWorkerStore store, CreationAddress address) =>
        InMemoryMapping.Read<RecordedValue>(store, address);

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
