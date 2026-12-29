using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Runtime.Services.Triggers;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

/// <summary>
/// One projection store's part of an activation switch, taken by itself, for a test of that store's rules. A host never
/// does this: its activation switch changes both stores beside the slot, in one commit. Each step here changes the store
/// as that switch does: an EF store stages the change and the step commits it in a transaction of its own, an in-memory
/// store changes under its lock.
/// </summary>
internal static class ProjectionSteps
{
    /// <summary>Switches the activation's bindings on and, when given, the replaced activation's off.</summary>
    public static Task SwitchAsync(EfWorkflowTriggerBindingStore store, string scope, string activationId, string? replacedActivationId = null) =>
        CommitAsync(store.Context, () => store.StageSwitchAsync(scope, activationId, replacedActivationId, deleteReplaced: false, CancellationToken.None));

    public static Task DeleteAsync(EfWorkflowTriggerBindingStore store, string scope, string activationId) =>
        CommitAsync(store.Context, () => store.StageDeletionAsync(scope, activationId, unlessServing: false, CancellationToken.None));

    /// <summary>
    /// Switches the activation's schedules on and, when given, the replaced activation's off. With
    /// <paramref name="deleteReplaced"/> the replaced projection is deleted instead, as a revert does.
    /// </summary>
    public static Task SwitchAsync(EfRecurringTriggerScheduleStore store, string scope, string activationId, string? replacedActivationId = null,
        bool deleteReplaced = false) =>
        CommitAsync(store.Context, () => store.StageSwitchAsync(scope, activationId, replacedActivationId, deleteReplaced, CancellationToken.None));

    public static Task DeleteAsync(EfRecurringTriggerScheduleStore store, string scope, string activationId) =>
        CommitAsync(store.Context, () => store.StageDeletionAsync(scope, activationId, unlessServing: false, CancellationToken.None));

    /// <summary><see cref="SwitchAsync(EfRecurringTriggerScheduleStore, string, string, string?, bool)"/>, for an in-memory store.</summary>
    public static void Switch(IInMemoryActivationProjection projection, string activationId, string? replacedActivationId = null, bool deleteReplaced = false)
    {
        lock (projection.SyncRoot)
        {
            projection.Switch(activationId, replacedActivationId);
            if (deleteReplaced)
                projection.Delete(replacedActivationId!);
        }
    }

    private static async Task CommitAsync(RuntimeDbContext context, Func<ValueTask<ProjectionStaging>> stage)
    {
        context.ChangeTracker.Clear();
        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            // No test that takes these steps has a second writer, so a state cannot move while it is read.
            Assert.NotEqual(ProjectionStaging.Moved, await stage());
            await context.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        finally
        {
            context.ChangeTracker.Clear();
        }
    }
}
