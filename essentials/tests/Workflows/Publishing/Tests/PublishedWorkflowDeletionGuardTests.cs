using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Xunit;

namespace Elsa.Workflows.Publishing.Tests;

public sealed class PublishedWorkflowDeletionGuardTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private readonly InMemoryWorkflowActivationAuthority _slots = new();
    private readonly InMemoryWorkflowExecutableSourceReferenceStore _references = new();

    [Fact]
    public async Task A_definition_with_active_slots_is_refused_and_the_slots_are_named()
    {
        await ActivateAsync("orders", "default");
        await ActivateAsync("orders", "canary");

        var refusal = await Assert.ThrowsAsync<WorkflowDefinitionStillPublishedException>(() => Guard().EnsureCanDeleteAsync("orders"));

        Assert.Equal("orders", refusal.DefinitionId);
        Assert.Equal(["canary", "default"], refusal.SlotNames.Order());
        Assert.Contains("'default'", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("Unpublish it first", refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>What an interrupted unpublish leaves: unpublishing again changes nothing, publishing again finishes it.</summary>
    [Fact]
    public async Task A_definition_with_only_a_live_published_executable_is_refused_with_advice_to_publish_it_again()
    {
        await _references.SaveAsync(PublishedReference("orders"));

        var refusal = await Assert.ThrowsAsync<WorkflowDefinitionStillPublishedException>(() => Guard().EnsureCanDeleteAsync("orders"));

        Assert.Empty(refusal.SlotNames);
        Assert.Contains("Publish it again in the same slot", refusal.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Unpublish it first", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unpublished_definition_can_be_deleted_while_another_one_is_published()
    {
        await ActivateAsync("orders", "default");
        var slot = await _slots.FindAsync("orders", "default");
        Assert.True((await _slots.TryDeactivateAsync("orders", "default", WorkflowActivationSource.Publishing, slot!.Revision, Now)).Succeeded);
        await _references.SaveAsync(PublishedReference("orders") with { DeletedAt = Now, DeletedReason = "Unpublished" });
        await ActivateAsync("invoices", "default");
        await _references.SaveAsync(PublishedReference("invoices"));

        await Guard().EnsureCanDeleteAsync("orders");
    }

    private PublishedWorkflowDeletionGuard Guard() => new(_slots, _references, TimeProvider.System);

    private async Task ActivateAsync(string definitionId, string slotName) =>
        Assert.True((await _slots.TryActivateAsync(new WorkflowActivationSlotRequest(
            definitionId, slotName, $"publication-{definitionId}-{slotName}", WorkflowActivationSource.Publishing, 0, Now))).Succeeded);

    private static WorkflowExecutableSourceReference PublishedReference(string definitionId) => new(
        $"reference-{definitionId}", $"artifact-{definitionId}", "WorkflowDefinition", definitionId, "1.0.0", definitionId,
        $"version-{definitionId}", "1.0.0", Now, Now, WorkflowExecutableReferenceScope.Published);
}
