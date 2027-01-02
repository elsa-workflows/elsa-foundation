using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests.Fixtures;

internal static class DefinitionReferencePages
{
    private static readonly DateTimeOffset PublishedAt = new(2026, 8, 20, 9, 0, 0, TimeSpan.Zero);

    public static async Task VerifyAsync(IWorkflowExecutableSourceReferenceStore store)
    {
        var firstOrder = Reference("ref-1", "acme-orders", "artifact-a");
        await store.SaveAsync(firstOrder with { SourceReferenceId = "ref-3" });
        await store.SaveAsync(firstOrder);
        await store.SaveAsync(Reference("ref-2", "acme-orders", "artifact-b"));

        // Other definitions sort first. Filtering after taking a page would miss the orders.
        foreach (var index in Enumerable.Range(1, 3))
            await store.SaveAsync(Reference($"other-{index}", "acme-invoices", "artifact-c"));

        var now = PublishedAt.AddMinutes(1);
        Assert.True(await store.RetireAsync("ref-3", now, "activation-replaced"));
        var live = await store.ListAllByDefinitionAsync(
            "acme-orders", WorkflowExecutableReferenceScope.Published, liveOnly: true, now: now);
        Assert.Equal(["ref-1", "ref-2"], live.Select(reference => reference.SourceReferenceId).Order(StringComparer.Ordinal));
        Assert.Empty(await store.ListAllByDefinitionAsync("acme-absent"));

        var first = await store.ListPageAsync(new(limit: 2) { DefinitionId = "acme-orders" });
        Assert.Equal(["ref-1", "ref-2"], first.Items.Select(reference => reference.SourceReferenceId));
        var token = Assert.IsType<string>(first.NextContinuationToken);
        var second = await store.ListPageAsync(new(limit: 2, continuationToken: token) { DefinitionId = "acme-orders" });
        Assert.Equal("ref-3", Assert.Single(second.Items).SourceReferenceId);
        Assert.Null(second.NextContinuationToken);
        Assert.All(first.Items.Concat(second.Items), reference => Assert.Equal("acme-orders", reference.DefinitionId));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.ListPageAsync(new(limit: 2, continuationToken: token) { DefinitionId = "acme-invoices" }).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.ListPageAsync(new(limit: 2, continuationToken: token)).AsTask());
    }

    private static WorkflowExecutableSourceReference Reference(string id, string definitionId, string artifactId) =>
        new(id, artifactId, "WorkflowDefinitionVersion", $"version-{artifactId}", "1.0.0",
            definitionId, $"version-{artifactId}", "1.0.0", PublishedAt, PublishedAt, WorkflowExecutableReferenceScope.Published);
}
