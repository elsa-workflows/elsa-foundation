using Elsa.Actors.Addressing;
using Elsa.Actors.Conformance;
using Elsa.Actors.Core;
using Elsa.Actors.Durable;
using Elsa.Actors.Testing.InMemory;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Persistence.InMemory.Testing;

namespace Elsa.Workflows.Engine.Tests.Durable;

public sealed class ActorContributionTests : ActorContributionTests<ActorValueRecord, WorkflowOutputProjection, WorkflowSamples>;

public sealed class WorkflowSamples : IContributionSamples<ActorValueRecord, WorkflowOutputProjection>
{
    public static ReadOnlySpan<ContributionRule> Supported => WorkflowContributions.Supported;
    public static ReadOnlySpan<InMemoryMapping> Mappings => InMemoryWorkflowContributions.Supported;
    public static ContributionRule Value => WorkflowContributions.Value;
    public static ContributionRule Output => WorkflowContributions.Output;
    public static ActorValueRecord Omitted(string key) =>
        new(ActorRecordedValueKind.Input, key, "step", ActorRecordedValueStatus.Withheld, 0, null, null);
    public static ActorValueRecord Recorded(byte[] payload) =>
        Omitted("secret") with { Status = ActorRecordedValueStatus.Recorded, Size = 1, Payload = payload };
    public static string Key(ActorValueRecord value) => value.Key;
    public static byte[]? Payload(ActorValueRecord value) => value.Payload;
    public static WorkflowOutputProjection Projection(string names, byte[]? bytes) => new(names, bytes);
    public static byte[]? Body(WorkflowOutputProjection output) => output.Value;
    public static ActorContributionContext[] Read(IWorkerStore store, CreationAddress address) =>
        [.. store.RecordedValuesFor(address).Select(row => row.Context)];
}
