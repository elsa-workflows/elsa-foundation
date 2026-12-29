using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Triggers;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class InMemoryWorkflowTriggerBindingStoreTests
{
    private readonly DateTimeOffset _now = new(2026, 7, 3, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void BuildId_IsBoundedDeterministicAndTupleSensitive()
    {
        var first = WorkflowTriggerBinding.BuildId(
            new string('a', 1_000),
            new string('b', 1_000),
            new string('c', 1_000));
        var replay = WorkflowTriggerBinding.BuildId(
            new string('a', 1_000),
            new string('b', 1_000),
            new string('c', 1_000));
        var differentTuple = WorkflowTriggerBinding.BuildId("ab", "c", "value");
        var ambiguousWithoutFraming = WorkflowTriggerBinding.BuildId("a", "bc", "value");

        Assert.Equal(first, replay);
        Assert.InRange(first.Length, 1, WorkflowTriggerBinding.MaximumIdLength);
        Assert.NotEqual(differentTuple, ambiguousWithoutFraming);
    }

    [Fact]
    public async Task PreparePublication_RejectsAnIdThatExceedsThePortableBound()
    {
        var store = new InMemoryWorkflowTriggerBindingStore();
        var binding = Binding("artifact-1", "node-a") with
        {
            TriggerBindingId = new string('x', WorkflowTriggerBinding.MaximumIdLength + 1),
            ActivationId = "publication-1",
            SlotId = "default"
        };

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await store.PrepareActivationAsync("publication-1", [binding]));
    }

    [Fact]
    public async Task Prepare_KeepsDistinctBindings_ForMultipleHashesOnOneNode()
    {
        var store = new InMemoryWorkflowTriggerBindingStore();
        await PrepareAsync(store, "publication-1",
            Binding("artifact-1", "node-a", stimulusHash: "sha256:v1"),
            Binding("artifact-1", "node-a", stimulusHash: "sha256:v2"));

        var bindings = await store.ListByActivationAsync("publication-1");

        Assert.Equal(2, bindings.Count);
        Assert.Equal(
            ["sha256:v1", "sha256:v2"],
            bindings.Select(b => b.StimulusHash).OrderBy(h => h, StringComparer.Ordinal));
    }

    [Fact]
    public async Task ListByActivation_ReturnsOnlyItsBindingsInIdOrder()
    {
        var store = new InMemoryWorkflowTriggerBindingStore();
        await PrepareAsync(store, "publication-1", Binding("artifact-1", "node-c"), Binding("artifact-1", "node-a"), Binding("artifact-1", "node-b"));
        await PrepareAsync(store, "publication-2", Binding("artifact-2", "node-a"));

        var bindings = await store.ListByActivationAsync("publication-1");

        Assert.Equal(3, bindings.Count);
        Assert.All(bindings, binding => Assert.Equal("publication-1", binding.ActivationId));
        Assert.Equal(bindings.Select(binding => binding.TriggerBindingId).Order(StringComparer.Ordinal), bindings.Select(binding => binding.TriggerBindingId));
    }

    private static ValueTask PrepareAsync(InMemoryWorkflowTriggerBindingStore store, string activationId, params WorkflowTriggerBinding[] bindings) =>
        store.PrepareActivationAsync(activationId, bindings.Select(binding => binding with { ActivationId = activationId, SlotId = "default" }).ToArray());

    private WorkflowTriggerBinding Binding(
        string artifactId,
        string nodeId,
        string stimulusHash = "sha256:event:hello") =>
        new(
            TriggerBindingId: WorkflowTriggerBinding.BuildId(artifactId, nodeId, stimulusHash),
            ArtifactId: artifactId,
            DefinitionId: "definition-1",
            ArtifactVersion: "1.0.0",
            ArtifactHash: "sha256:artifact",
            ExecutableNodeId: nodeId,
            StimulusType: "Event",
            StimulusHash: stimulusHash,
            CorrelationScope: null,
            Metadata: new Dictionary<string, string>(),
            CreatedAt: _now);
}
