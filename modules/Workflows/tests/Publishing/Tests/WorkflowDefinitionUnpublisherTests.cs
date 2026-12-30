using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Handlers;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Xunit;

namespace Elsa.Workflows.Publishing.Tests;

public sealed class WorkflowDefinitionUnpublisherTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    private readonly InMemoryWorkflowActivationAuthority _slots = new();
    private readonly SlotUnpublisher _slotUnpublisher = new();

    [Fact]
    public async Task Every_active_slot_of_the_definitions_is_unpublished()
    {
        await ActivateAsync("orders", "default");
        await ActivateAsync("orders", "canary");
        await ActivateAsync("invoices", "default");
        await ActivateAsync("payments", "default");
        var retired = await ActivateAsync("orders", "retired");
        Assert.True((await _slots.TryDeactivateAsync("orders", "retired", WorkflowActivationSource.Publishing, retired.Revision, Now)).Succeeded);

        await UnpublishAsync("orders", "invoices");

        Assert.Equal(["invoices/default", "orders/canary", "orders/default"], _slotUnpublisher.Unpublished.Order());
    }

    [Fact]
    public async Task A_slot_that_cannot_be_unpublished_is_named_with_the_reason()
    {
        await ActivateAsync("orders", "default");
        _slotUnpublisher.Failure = new PublicationActivationException(new(PublicationFailureCodes.SlotOwnerConflict, "Another source owns the slot."));

        var refusal = await Assert.ThrowsAsync<WorkflowDefinitionStillPublishedException>(() => UnpublishAsync("orders"));

        Assert.Equal(("orders", "default"), (refusal.DefinitionId, Assert.Single(refusal.SlotNames)));
        Assert.Contains("Another source owns the slot.", refusal.Message, StringComparison.Ordinal);
    }

    private Task UnpublishAsync(params string[] definitionIds) =>
        new WorkflowDefinitionUnpublisher(_slots, _slotUnpublisher).UnpublishAsync(definitionIds);

    private async Task<WorkflowActivationSlot> ActivateAsync(string definitionId, string slotName)
    {
        Assert.True((await _slots.TryActivateAsync(new WorkflowActivationSlotRequest(
            definitionId, slotName, $"publication-{definitionId}-{slotName}", WorkflowActivationSource.Publishing, 0, Now))).Succeeded);
        return (await _slots.FindAsync(definitionId, slotName))!;
    }

    private sealed class SlotUnpublisher : IPublicationSlotUnpublisher
    {
        public List<string> Unpublished { get; } = [];
        public Exception? Failure { get; set; }

        public Task<WorkflowActivationSlot> UnpublishAsync(string workflowDefinitionId, string slotName, CancellationToken cancellationToken)
        {
            if (Failure is not null)
                throw Failure;
            Unpublished.Add($"{workflowDefinitionId}/{slotName}");
            return Task.FromResult<WorkflowActivationSlot>(null!);
        }

        public Task<WorkflowActivationSlot> UnpublishAtRevisionAsync(string workflowDefinitionId, string slotName, long expectedRevision, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
