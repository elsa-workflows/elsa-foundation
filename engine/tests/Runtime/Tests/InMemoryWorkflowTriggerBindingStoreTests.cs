using Elsa.Workflows.Runtime.Core.Contracts;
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

        var bindings = await store.ListAllByArtifactAsync("artifact-1");

        Assert.Equal(2, bindings.Count);
        Assert.Equal(
            ["sha256:v1", "sha256:v2"],
            bindings.Select(b => b.StimulusHash).OrderBy(h => h, StringComparer.Ordinal));
    }

    [Fact]
    public async Task ListByStimulus_MatchesAcrossArtifacts_ButFiltersByType()
    {
        var store = new InMemoryWorkflowTriggerBindingStore();
        await ServeAsync(store, "publication-1",
            Binding("artifact-1", "node-a", stimulusType: "Event", stimulusHash: "sha256:shared"),
            Binding("artifact-2", "node-a", stimulusType: "Event", stimulusHash: "sha256:shared"),
            Binding("artifact-3", "node-a", stimulusType: "Signal", stimulusHash: "sha256:shared"));

        var matches = (await store.ListByStimulusAsync(
            new WorkflowTriggerBindingPageQuery("Event", "sha256:shared"))).Items;

        Assert.Equal(
            ["artifact-1", "artifact-2"],
            matches.Select(binding => binding.ArtifactId).OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public async Task ListByStimulus_PagesOnlyActiveMatchesInStableBindingOrder()
    {
        var store = new InMemoryWorkflowTriggerBindingStore();
        await ServeAsync(store, "publication-1",
            Binding("artifact-c", "node", stimulusHash: "sha256:shared"),
            Binding("artifact-a", "node", stimulusHash: "sha256:shared"),
            Binding("artifact-d", "node", stimulusHash: "sha256:shared"));
        await PrepareAsync(store, "publication-prepared", Binding("artifact-b", "node", stimulusHash: "sha256:shared"));

        var first = await store.ListByStimulusAsync(
            new WorkflowTriggerBindingPageQuery("Event", "sha256:shared", limit: 2));
        var second = await store.ListByStimulusAsync(
            new WorkflowTriggerBindingPageQuery(
                "Event",
                "sha256:shared",
                limit: 2,
                continuationToken: first.NextContinuationToken));

        Assert.Equal(
            ["artifact-a", "artifact-c"],
            first.Items.Select(binding => binding.ArtifactId));
        Assert.Equal(["artifact-d"], second.Items.Select(binding => binding.ArtifactId));
        Assert.Equal(3, first.TotalCount);
        Assert.Null(second.NextContinuationToken);
    }

    [Fact]
    public async Task ListByStimulus_RejectsAContinuationFromAnotherStimulus()
    {
        var store = new InMemoryWorkflowTriggerBindingStore();
        await ServeAsync(store, "publication-1",
            Binding("artifact-a", "node", stimulusHash: "sha256:shared"),
            Binding("artifact-b", "node", stimulusHash: "sha256:shared"));
        var first = await store.ListByStimulusAsync(
            new WorkflowTriggerBindingPageQuery("Event", "sha256:shared", limit: 1));

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await store.ListByStimulusAsync(new WorkflowTriggerBindingPageQuery(
                "Event",
                "sha256:other",
                limit: 1,
                continuationToken: first.NextContinuationToken)));
    }

    [Fact]
    public async Task ListByStimulus_RejectsATamperedContinuationChecksum()
    {
        var store = new InMemoryWorkflowTriggerBindingStore();
        await ServeAsync(store, "publication-1",
            Binding("artifact-a", "node", stimulusHash: "sha256:shared"),
            Binding("artifact-b", "node", stimulusHash: "sha256:shared"));
        var first = await store.ListByStimulusAsync(
            new WorkflowTriggerBindingPageQuery("Event", "sha256:shared", limit: 1));
        var continuation = Assert.IsType<string>(first.NextContinuationToken);
        var tampered = continuation[..^1] + (continuation[^1] == 'A' ? 'B' : 'A');

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await store.ListByStimulusAsync(new WorkflowTriggerBindingPageQuery(
                "Event",
                "sha256:shared",
                limit: 1,
                continuationToken: tampered)));
    }

    [Fact]
    public async Task ListByStimulus_ResumesAfterTheBoundaryAcrossConcurrentChanges()
    {
        var store = new InMemoryWorkflowTriggerBindingStore();
        await ServeAsync(store, "publication-1",
            Binding("artifact-b", "node", stimulusHash: "sha256:shared"),
            Binding("artifact-d", "node", stimulusHash: "sha256:shared"));
        var first = await store.ListByStimulusAsync(
            new WorkflowTriggerBindingPageQuery("Event", "sha256:shared", limit: 1));

        await ServeAsync(store, "publication-2",
            Binding("artifact-a", "node", stimulusHash: "sha256:shared"),
            Binding("artifact-c", "node", stimulusHash: "sha256:shared"));
        var resumed = await store.ListByStimulusAsync(
            new WorkflowTriggerBindingPageQuery(
                "Event",
                "sha256:shared",
                limit: 10,
                continuationToken: first.NextContinuationToken));

        var boundary = Assert.Single(first.Items).TriggerBindingId;
        var expectedResumed = (await store.ListAllByArtifactAsync("artifact-a"))
            .Concat(await store.ListAllByArtifactAsync("artifact-b"))
            .Concat(await store.ListAllByArtifactAsync("artifact-c"))
            .Concat(await store.ListAllByArtifactAsync("artifact-d"))
            .Where(binding => StringComparer.Ordinal.Compare(binding.TriggerBindingId, boundary) > 0)
            .OrderBy(binding => binding.TriggerBindingId, StringComparer.Ordinal)
            .Select(binding => binding.ArtifactId);
        Assert.Equal(expectedResumed, resumed.Items.Select(binding => binding.ArtifactId));
        Assert.Equal(4, resumed.TotalCount);
        Assert.Null(resumed.NextContinuationToken);
    }

    [Fact]
    public async Task ListByStimulusType_PagesOnlyActiveMatchesInStableBindingOrder()
    {
        var store = new InMemoryWorkflowTriggerBindingStore();
        await ServeAsync(store, "publication-1",
            Binding("artifact-c", "node", stimulusType: "Event"),
            Binding("artifact-a", "node", stimulusType: "Event"),
            Binding("artifact-d", "node", stimulusType: "Event"),
            Binding("artifact-signal", "node", stimulusType: "Signal"));
        await PrepareAsync(store, "publication-prepared", Binding("artifact-b", "node", stimulusType: "Event"));

        var first = await store.ListByStimulusTypeAsync(
            new WorkflowTriggerBindingTypePageQuery("Event", limit: 2));
        var second = await store.ListByStimulusTypeAsync(
            new WorkflowTriggerBindingTypePageQuery(
                "Event",
                limit: 2,
                continuationToken: first.NextContinuationToken));

        var expected = (await store.ListAllByArtifactAsync("artifact-a"))
            .Concat(await store.ListAllByArtifactAsync("artifact-c"))
            .Concat(await store.ListAllByArtifactAsync("artifact-d"))
            .OrderBy(binding => binding.TriggerBindingId, StringComparer.Ordinal)
            .Select(binding => binding.ArtifactId)
            .ToArray();
        Assert.Equal(
            expected.Take(2),
            first.Items.Select(binding => binding.ArtifactId));
        Assert.Equal(expected.Skip(2), second.Items.Select(binding => binding.ArtifactId));
        Assert.Equal(3, first.TotalCount);
        Assert.NotNull(first.NextContinuationToken);
        Assert.Null(second.NextContinuationToken);
    }

    [Fact]
    public async Task ListByStimulusType_RejectsAContinuationFromAnotherType()
    {
        var store = new InMemoryWorkflowTriggerBindingStore();
        await ServeAsync(store, "publication-1",
            Binding("artifact-a", "node", stimulusType: "Event"),
            Binding("artifact-b", "node", stimulusType: "Event"));
        var first = await store.ListByStimulusTypeAsync(
            new WorkflowTriggerBindingTypePageQuery("Event", limit: 1));

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await store.ListByStimulusTypeAsync(
                new WorkflowTriggerBindingTypePageQuery(
                    "Signal",
                    limit: 1,
                    continuationToken: first.NextContinuationToken)));
    }

    [Fact]
    public async Task PublicationAndArtifactPages_AreOrderedBoundedAndQueryBound()
    {
        var store = new InMemoryWorkflowTriggerBindingStore();
        await PrepareAsync(store, "publication-a",
            Binding("artifact-c", "node", stimulusHash: "sha256:c"),
            Binding("artifact-a", "node", stimulusHash: "sha256:a"),
            Binding("artifact-b", "node", stimulusHash: "sha256:b"));

        var first = await store.ListByActivationAsync(
            new WorkflowTriggerBindingActivationPageQuery("publication-a", limit: 2));
        var second = await store.ListByActivationAsync(
            new WorkflowTriggerBindingActivationPageQuery(
                "publication-a",
                limit: 2,
                continuationToken: first.NextContinuationToken));

        Assert.Equal(3, first.TotalCount);
        Assert.Equal(
            first.Items.Concat(second.Items).Select(binding => binding.TriggerBindingId).Order(StringComparer.Ordinal),
            first.Items.Concat(second.Items).Select(binding => binding.TriggerBindingId));
        Assert.NotNull(first.NextContinuationToken);
        Assert.Null(second.NextContinuationToken);
        await Assert.ThrowsAsync<ArgumentException>(async () => await store.ListByArtifactAsync(
            new WorkflowTriggerBindingArtifactPageQuery(
                "artifact-a",
                continuationToken: first.NextContinuationToken)));
    }

    [Fact]
    public async Task ListAllByPublicationAndArtifact_TraversesEveryBoundedPage()
    {
        var store = new InMemoryWorkflowTriggerBindingStore();
        await PrepareAsync(store, "publication-shared", Enumerable.Range(0, WorkflowTriggerBindingPageQuery.MaximumLimit + 1)
            .Select(index => Binding("artifact-shared", $"node-{index:D3}", stimulusHash: $"sha256:{index:D3}")).ToArray());

        var publication = await store.ListAllByActivationAsync("publication-shared");
        var artifact = await store.ListAllByArtifactAsync("artifact-shared");

        Assert.Equal(WorkflowTriggerBindingPageQuery.MaximumLimit + 1, publication.Count);
        Assert.Equal(publication.Select(binding => binding.TriggerBindingId).Order(StringComparer.Ordinal), publication.Select(binding => binding.TriggerBindingId));
        Assert.Equal(publication, artifact);
    }

    [Fact]
    public void PageQuery_RejectsBlankAndOversizedContinuations()
    {
        Assert.Throws<ArgumentException>(() =>
            new WorkflowTriggerBindingPageQuery("Event", "shared", continuationToken: " "));
        Assert.Throws<ArgumentException>(() =>
            new WorkflowTriggerBindingPageQuery(
                "Event",
                "shared",
                continuationToken: new string('x', WorkflowTriggerBindingPageQuery.MaximumContinuationTokenLength + 1)));
    }

    [Fact]
    public void Page_RejectsNonAdvancingEmptyAndOversizedProviderContinuations()
    {
        var query = new WorkflowTriggerBindingPageQuery(
            "Event",
            "sha256:shared",
            limit: 1,
            continuationToken: "current");
        var binding = Binding("artifact-a", "node", stimulusHash: "sha256:shared");

        Assert.Throws<ArgumentException>(() =>
            new WorkflowTriggerBindingPage(query, [binding], totalCount: 1, nextContinuationToken: "current"));
        Assert.Throws<ArgumentException>(() =>
            new WorkflowTriggerBindingPage(query, [], totalCount: 1, nextContinuationToken: "next"));
        Assert.Throws<ArgumentException>(() =>
            new WorkflowTriggerBindingPage(
                query,
                [binding],
                totalCount: 1,
                nextContinuationToken: new string(
                    'x',
                    WorkflowTriggerBindingPageQuery.MaximumContinuationTokenLength + 1)));
    }

    [Fact]
    public async Task ListAllByStimulus_TraversesEveryBoundedPage()
    {
        var store = new InMemoryWorkflowTriggerBindingStore();
        await ServeAsync(store, "publication-1", Enumerable.Range(0, WorkflowTriggerBindingPageQuery.MaximumLimit + 1)
            .Select(index => Binding($"artifact-{index:D3}", "node", stimulusHash: "sha256:shared")).ToArray());

        var matches = await store.ListAllByStimulusAsync("Event", "sha256:shared");

        Assert.Equal(WorkflowTriggerBindingPageQuery.MaximumLimit + 1, matches.Count);
        Assert.Equal(matches.Count, matches.Select(binding => binding.TriggerBindingId).Distinct().Count());
    }

    [Fact]
    public async Task ListAllByStimulusType_TraversesEveryBoundedPage()
    {
        var store = new InMemoryWorkflowTriggerBindingStore();
        await ServeAsync(store, "publication-1", Enumerable.Range(0, WorkflowTriggerBindingTypePageQuery.MaximumLimit + 1)
            .Select(index => Binding($"artifact-{index:D3}", "node", stimulusType: "Event", stimulusHash: $"sha256:event:{index:D3}"))
            .Append(Binding("ignored-artifact", "node", stimulusType: "Signal")).ToArray());

        var matches = await store.ListAllByStimulusTypeAsync("Event");

        Assert.Equal(WorkflowTriggerBindingTypePageQuery.MaximumLimit + 1, matches.Count);
        Assert.All(matches, binding => Assert.Equal("Event", binding.StimulusType));
        Assert.Equal(matches.Count, matches.Select(binding => binding.TriggerBindingId).Distinct().Count());
    }

    private static async Task ServeAsync(InMemoryWorkflowTriggerBindingStore store, string activationId, params WorkflowTriggerBinding[] bindings)
    {
        await PrepareAsync(store, activationId, bindings);
        await store.ActivateAsync(activationId, replacedActivationId: null);
    }

    private static ValueTask PrepareAsync(InMemoryWorkflowTriggerBindingStore store, string activationId, params WorkflowTriggerBinding[] bindings) =>
        store.PrepareActivationAsync(activationId, bindings.Select(binding => binding with { ActivationId = activationId, SlotId = "default" }).ToArray());

    private WorkflowTriggerBinding Binding(
        string artifactId,
        string nodeId,
        string stimulusType = "Event",
        string stimulusHash = "sha256:event:hello") =>
        new(
            TriggerBindingId: WorkflowTriggerBinding.BuildId(artifactId, nodeId, stimulusHash),
            ArtifactId: artifactId,
            DefinitionId: "definition-1",
            ArtifactVersion: "1.0.0",
            ArtifactHash: "sha256:artifact",
            ExecutableNodeId: nodeId,
            StimulusType: stimulusType,
            StimulusHash: stimulusHash,
            CorrelationScope: null,
            Metadata: new Dictionary<string, string>(),
            CreatedAt: _now);
}
