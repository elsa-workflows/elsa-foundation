using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Tests.Fixtures;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class ReusableActivityRuntimeStoreTests
{
    [Fact]
    public void InvocationOrigin_Uses_LengthFramed_KindAware_FullSha256_Namespaces()
    {
        var left = new ActivityInvocationOrigin(
        [
            new(ActivityInvocationOriginSegmentKind.AuthoredNode, "ab"),
            new(ActivityInvocationOriginSegmentKind.NestedPlacement, "c")
        ]);
        var right = new ActivityInvocationOrigin(
        [
            new(ActivityInvocationOriginSegmentKind.AuthoredNode, "a"),
            new(ActivityInvocationOriginSegmentKind.NestedPlacement, "bc")
        ]);
        var otherKind = new ActivityInvocationOrigin(
        [
            new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "ab"),
            new(ActivityInvocationOriginSegmentKind.NestedPlacement, "c")
        ]);

        var placementNamespace = left.ComputePlacementNamespace();

        Assert.Equal(64, placementNamespace.Length);
        Assert.Equal(placementNamespace.ToLowerInvariant(), placementNamespace);
        Assert.NotEqual(placementNamespace, right.ComputePlacementNamespace());
        Assert.NotEqual(placementNamespace, otherKind.ComputePlacementNamespace());
    }

    [Fact]
    public void ExecutableTemplate_Flattens_A_Deep_Graph_Iteratively()
    {
        const int depth = 2_000;
        var node = Node($"node-{depth - 1}");
        for (var index = depth - 2; index >= 0; index--)
            node = Node($"node-{index}", node);

        var template = Template("template-deep", "sha256:deep", node);

        Assert.Equal(depth, template.NodesById.Count);
        Assert.Equal($"node-{depth - 1}", template.NodesById[$"node-{depth - 1}"].ExecutableNodeId);
    }

    [Fact]
    public async Task TemplateStore_Indexes_Exact_Id_And_Hash_And_Rejects_Identity_Collisions()
    {
        var store = new InMemoryExecutableActivityTemplateStore();
        var template = Template("template-1", "sha256:one", Node("node-1"));

        await store.SaveAsync(template);

        Assert.Same(template, await store.FindAsync("template-1"));
        Assert.Same(template, await store.FindByHashAsync("sha256:one"));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await store.SaveAsync(Template("template-1", "sha256:other", Node("node-2"))));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await store.SaveAsync(Template("template-other", "sha256:one", Node("node-3"))));
    }

    [Fact]
    public async Task TemplateStore_Allows_Exact_Resave_But_Rejects_Same_Identity_With_Different_Content()
    {
        var store = new InMemoryExecutableActivityTemplateStore();
        var template = Template("template-1", "sha256:one", Node("node-1"));

        await store.SaveAsync(template);
        await store.SaveAsync(Template(
            "template-1",
            "sha256:one",
            Node("node-1"),
            DateTimeOffset.UnixEpoch.AddMinutes(1)));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await store.SaveAsync(Template("template-1", "sha256:one", Node("different-node"))));
        Assert.Contains("different content", exception.Message, StringComparison.Ordinal);
        Assert.Same(template, await store.FindAsync("template-1"));
    }

    [Fact]
    public async Task TemplateStore_Reads_Finite_Ordered_Pages()
    {
        var store = new InMemoryExecutableActivityTemplateStore();
        await store.SaveAsync(Template("template-c", "sha256:c", Node("node-c")));
        await store.SaveAsync(Template("template-a", "sha256:a", Node("node-a")));
        await store.SaveAsync(Template("template-b", "sha256:b", Node("node-b")));

        var first = await store.ListPageAsync(new RuntimeStorePageRequest(limit: 2));
        var second = await store.ListPageAsync(new RuntimeStorePageRequest(limit: 2, first.NextContinuationToken));

        Assert.Equal(["template-a", "template-b"], first.Items.Select(template => template.TemplateId));
        Assert.NotNull(first.NextContinuationToken);
        Assert.Equal(["template-c"], second.Items.Select(template => template.TemplateId));
        Assert.Null(second.NextContinuationToken);
    }

    private static ExecutableActivityTemplate Template(
        string id,
        string hash,
        ExecutableNode root,
        DateTimeOffset? createdAt = null) => new(
        id,
        hash,
        root,
        new Dictionary<string, WorkflowExecutableResumeTarget>(),
        [],
        [],
        [new RuntimeRequirement("test.consumer", "1")],
        "provider/1",
        new Dictionary<string, string>(),
        createdAt ?? DateTimeOffset.UnixEpoch);

    private static ExecutableNode Node(string id, ExecutableNode? child = null) => new(
        id,
        $"authored-{id}",
        "test.activity",
        "1",
        new RuntimeActivityDescriptor("test.consumer", "1", JsonSerializer.SerializeToElement(new { id })),
        new Dictionary<string, RuntimeInputBinding>(),
        new Dictionary<string, RuntimeOutputCapture>(),
        new Dictionary<string, string>(),
        child is null ? [] : [new ExecutableChildSlot("Body", [child])]);
}
