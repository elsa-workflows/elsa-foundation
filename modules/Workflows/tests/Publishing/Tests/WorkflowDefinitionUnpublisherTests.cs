using Elsa.Workflows.Design.Persistence.Core.Constants;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Design.Persistence.Core.Filters;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Design.Tests.Infrastructure;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Elsa.Workflows.Publishing.Tests;

public sealed class WorkflowDefinitionUnpublisherTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    private readonly InMemoryWorkflowActivationAuthority _slots = new();
    private readonly SlotUnpublisher _slotUnpublisher = new();
    private readonly InMemoryDistributedLockProvider _locks = new();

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
    public async Task A_publish_that_was_running_during_the_deletion_is_undone()
    {
        var publish = await _locks.AcquireLockAsync(WorkflowDesignPersistenceLockKeys.DefinitionKey("orders"));

        var unpublish = UnpublishAsync("orders");
        Assert.False(unpublish.IsCompleted);
        await ActivateAsync("orders", "default");
        await publish.DisposeAsync();
        await unpublish;

        Assert.Equal(["orders/default"], _slotUnpublisher.Unpublished);
    }

    [Fact]
    public async Task A_definition_that_stays_in_service_is_reported_after_the_others_are_unpublished()
    {
        await ActivateAsync("orders", "default");
        await ActivateAsync("invoices", "default");
        _slotUnpublisher.Failing = "orders";

        var failure = await Assert.ThrowsAsync<DeletedWorkflowStillPublishedException>(() => UnpublishAsync("orders", "invoices"));

        Assert.Equal(["orders"], failure.DefinitionIds);
        Assert.Contains("The database went away.", failure.ToString(), StringComparison.Ordinal);
        Assert.Equal(["invoices/default"], _slotUnpublisher.Unpublished);
    }

    [Fact]
    public async Task An_empty_slot_whose_withdrawal_is_not_confirmed_yet_is_out_of_service()
    {
        var slot = await ActivateAsync("orders", "default");
        _slotUnpublisher.Failing = "orders";
        _slotUnpublisher.BeforeFailure = () => _slots.TryDeactivateAsync("orders", "default", WorkflowActivationSource.Publishing, slot.Revision, Now);

        await UnpublishAsync("orders");
    }

    [Fact]
    public async Task A_definition_that_another_source_put_in_service_is_refused()
    {
        await ActivateAsync("orders", "default");
        await NewUnpublisher().EnsureCanUnpublishAsync(["orders", "unpublished"]);
        await ActivateAsync("invoices", "default", new WorkflowActivationSource("other", "source"));

        var refusal = await Assert.ThrowsAsync<WorkflowDefinitionStillPublishedException>(() => NewUnpublisher().EnsureCanUnpublishAsync(["orders", "invoices"]));

        Assert.Equal(("invoices", "default"), (refusal.DefinitionId, Assert.Single(refusal.SlotNames)));
    }

    [Fact]
    public async Task Shell_start_unpublishes_what_was_deleted_but_stayed_in_service()
    {
        var references = new InMemoryWorkflowExecutableSourceReferenceStore();
        foreach (var definitionId in new[] { "orders", "invoices" })
        {
            var slot = await ActivateAsync(definitionId, "default");
            await references.SaveAsync(new WorkflowExecutableSourceReference($"reference-{definitionId}", "artifact",
                WorkflowExecutableSourceKinds.WorkflowDefinitionVersion, definitionId, "1.0.0", definitionId, "version", "1.0.0",
                Now, Now, WorkflowExecutableReferenceScope.Published, ActivationId: slot.ActiveActivationId, SlotId: slot.SlotId));
        }
        var definitions = new Definitions(new WorkflowDefinition { Id = "orders", Name = "Orders", DeletedAt = Now }, new WorkflowDefinition { Id = "invoices", Name = "Invoices" });

        await new UnpublishDeletedWorkflowsStartupTask(new OccupiedActivationSlots(references, _slots, TimeProvider.System), NewUnpublisher(),
            NullLogger<UnpublishDeletedWorkflowsStartupTask>.Instance, definitions).ExecuteAsync(CancellationToken.None);

        Assert.Equal(["orders/default"], _slotUnpublisher.Unpublished);
    }

    private Task UnpublishAsync(params string[] definitionIds) => NewUnpublisher().UnpublishDeletedAsync(definitionIds);

    private WorkflowDefinitionUnpublisher NewUnpublisher() =>
        new(_slots, _slotUnpublisher, _locks, NullLogger<WorkflowDefinitionUnpublisher>.Instance);

    private async Task<WorkflowActivationSlot> ActivateAsync(string definitionId, string slotName, WorkflowActivationSource? source = null)
    {
        Assert.True((await _slots.TryActivateAsync(new WorkflowActivationSlotRequest(
            definitionId, slotName, $"publication-{definitionId}-{slotName}", source ?? WorkflowActivationSource.Publishing, 0, Now))).Succeeded);
        return (await _slots.FindAsync(definitionId, slotName))!;
    }

    private sealed class Definitions(params WorkflowDefinition[] items) : IWorkflowDefinitionStore
    {
        public Task<WorkflowDefinition?> FindByIdAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult(items.SingleOrDefault(item => item.Id == id));
        public Task<WorkflowDefinition> GetAsync(string id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkflowDefinition>> ListAsync(WorkflowDefinitionFilter filter, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class SlotUnpublisher : IPublicationSlotUnpublisher
    {
        public List<string> Unpublished { get; } = [];
        public string? Failing { get; set; }
        public Func<ValueTask<WorkflowActivationTransition>>? BeforeFailure { get; set; }

        public async Task<WorkflowActivationSlot> UnpublishAsync(string workflowDefinitionId, string slotName, CancellationToken cancellationToken)
        {
            if (workflowDefinitionId == Failing)
            {
                if (BeforeFailure is not null)
                    await BeforeFailure();
                throw new InvalidOperationException("The database went away.");
            }

            Unpublished.Add($"{workflowDefinitionId}/{slotName}");
            return null!;
        }

        public Task<WorkflowActivationSlot> UnpublishAtRevisionAsync(string workflowDefinitionId, string slotName, long expectedRevision, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
