using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Configuration;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

/// <summary>
/// The executable protection rows (#6350) the activation switch keeps in its commit, run against one migrated provider
/// database: opened by activation and repair, stamped superseded once no slot of the scope serves the artifact, reopened
/// by a revert, and read as material retention roots until released.
/// </summary>
internal static class KernelExecutableProtectionContract
{
    internal static async Task RunAsync(RuntimeDbContext context)
    {
        await context.Database.MigrateAsync();
        var clock = new FakeTimeProvider(new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        IPersistenceAccessContextAccessor access = new AdmissionAccess();
        var codec = new AdmissionCodec();
        IWorkflowExecutableStore materials = new EfWorkflowExecutableStore(context, access);
        var references = new EfWorkflowExecutableSourceReferenceStore(context, access, codec, clock);
        var authority = new EfWorkflowActivationAuthority(context, access);
        var bindings = new EfWorkflowTriggerBindingStore(context, access);
        var schedules = new EfRecurringTriggerScheduleStore(context, access, codec);
        var activationSwitch = new EfWorkflowActivationSwitch(authority, bindings, references, access, clock, schedules);
        WorkflowActivationCoordinator Coordinator(IWorkflowTriggerIndexObserver? observer = null) => new(materials, authority, activationSwitch,
            references, new WorkflowExecutableRootWriteLeaseManager(materials, Options.Create(new WorkflowExecutableGarbageCollectionOptions()), clock),
            clock, null, bindings, schedules, observer is null ? [] : [observer]);

        async Task<RuntimeExecutionMaterial> ModelAsync(string behavior)
        {
            var definition = JsonSerializer.SerializeToElement(new { behavior });
            var seed = new WorkflowExecutableIdentity("pending", "content-producer", "producer-version", "1", "pending");
            var draft = new RuntimeModelMaterial(1, seed, new("test.model", 1), "test-model-v1", definition, new(1, []), [], [], []);
            var hash = draft.ComputeContentHash();
            await materials.SaveModelAsync(new(1, seed with { ArtifactId = hash, ArtifactHash = hash }, draft.Protocol, draft.Profile, definition,
                draft.InputContract, [], [], []));
            return (await materials.FindMaterialAsync(hash))!;
        }

        WorkflowMaterialActivationCommand Command(string definition, RuntimeExecutionMaterial material, string activation, long revision) =>
            new(definition, material, new("candidate", material.Identity.ArtifactId, "authored-model", definition + "-version", "1", definition,
                definition + "-version", "1", clock.GetUtcNow(), clock.GetUtcNow(), WorkflowExecutableReferenceScope.Published),
                "default", activation, WorkflowActivationSource.Publishing, revision);

        async Task<RuntimeKernelExecutableProtectionEntity?> RowAsync(RuntimeExecutionMaterial material) =>
            await context.KernelExecutableProtections.AsNoTracking()
                .SingleOrDefaultAsync(row => row.ArtifactIdHash == EfRuntimeOperationalStoreSupport.Hash(material.Identity.ArtifactId));

        async Task<string?> UnpublishedAsync(string definition) =>
            await context.WorkflowActivationSlots.AsNoTracking()
                .Where(row => row.WorkflowDefinitionIdHash == EfRuntimeOperationalStoreSupport.Hash(definition))
                .Select(row => row.UnpublishedArtifactIdHash).SingleAsync();

        var first = await ModelAsync("first");
        var second = await ModelAsync("second");
        var shared = await ModelAsync("shared");
        var activatedAt = clock.GetUtcNow().UtcTicks;

        // Activation opens the artifact's row in its own commit.
        var one = await Coordinator().ActivateMaterialAsync(Command("one", first, "one-first", 0));
        Assert.True(one.Succeeded);
        var opened = Assert.IsType<RuntimeKernelExecutableProtectionEntity>(await RowAsync(first));
        Assert.Equal((activatedAt, null, null, 1L), (opened.ActivatedAtUtcTicks, opened.SupersededAtUtcTicks, opened.ReleasedAtUtcTicks, opened.Revision));
        Assert.Equal(EfRuntimeOperationalStoreSupport.Encode(first.Identity.ArtifactId), opened.ArtifactId);

        // A refused switch, here at a stale revision, writes no row.
        Assert.False((await Coordinator().ActivateMaterialAsync(Command("one", second, "one-stale", 0))).Succeeded);
        Assert.Null(await RowAsync(second));

        // A switch whose observer fails is reverted: the restored artifact's row is reopened, the reverted one superseded.
        clock.Advance(TimeSpan.FromMinutes(1));
        var reverted = await Coordinator(new ThrowOnceObserver()).ActivateMaterialAsync(Command("one", second, "one-reverted", one.Slot.Revision));
        Assert.False(reverted.Succeeded);
        Assert.Equal("one-first", reverted.Slot.ActiveActivationId);
        var reopened = (await RowAsync(first))!;
        Assert.Null(reopened.SupersededAtUtcTicks);
        Assert.Equal(clock.GetUtcNow().UtcTicks, reopened.ActivatedAtUtcTicks);
        Assert.Equal(clock.GetUtcNow().UtcTicks, (await RowAsync(second))!.SupersededAtUtcTicks);

        // Replacing the artifact stamps its row superseded, and activating the superseded one again reopens it.
        clock.Advance(TimeSpan.FromMinutes(1));
        var replaced = await Coordinator().ActivateMaterialAsync(Command("one", second, "one-second", reverted.Slot.Revision));
        Assert.True(replaced.Succeeded);
        Assert.Equal(clock.GetUtcNow().UtcTicks, (await RowAsync(first))!.SupersededAtUtcTicks);
        Assert.Equal((null, null), ((await RowAsync(second))!.SupersededAtUtcTicks, (await RowAsync(second))!.ReleasedAtUtcTicks));

        // The same artifact serving another slot keeps its row open when one of its slots moves off it.
        var twoShared = await Coordinator().ActivateMaterialAsync(Command("two", shared, "two-shared", 0));
        var threeShared = await Coordinator().ActivateMaterialAsync(Command("three", shared, "three-shared", 0));
        Assert.True(twoShared.Succeeded && threeShared.Succeeded);
        var twoFirst = await Coordinator().ActivateMaterialAsync(Command("two", first, "two-first", twoShared.Slot.Revision));
        Assert.True(twoFirst.Succeeded);
        Assert.Null((await RowAsync(shared))!.SupersededAtUtcTicks);
        Assert.Null((await RowAsync(first))!.SupersededAtUtcTicks);

        // Deactivating the last slot that serves it stamps it.
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True((await Coordinator().DeactivateMaterialAsync(new("three", shared, "default", WorkflowActivationSource.Publishing,
            threeShared.Slot.Revision))).Succeeded);
        Assert.Equal(clock.GetUtcNow().UtcTicks, (await RowAsync(shared))!.SupersededAtUtcTicks);
        // Its slot remembers it, because a restore needs it. A slot that only moved on to another artifact does not.
        Assert.Equal(EfRuntimeOperationalStoreSupport.Hash(shared.Identity.ArtifactId), await UnpublishedAsync("three"));
        Assert.Equal("three-shared", (await authority.FindAsync("three", "default"))!.UnpublishedActivationId);
        Assert.Null(await UnpublishedAsync("one"));

        // A repaired slot protects the artifact it serves.
        await context.KernelExecutableProtections.Where(row => row.ArtifactIdHash == EfRuntimeOperationalStoreSupport.Hash(second.Identity.ArtifactId))
            .ExecuteDeleteAsync();
        await bindings.DeleteByActivationAsync("one-second");
        await schedules.DeleteByActivationAsync("one-second");
        await bindings.PrepareActivationAsync("one-second", []);
        await schedules.PrepareActivationAsync("one-second", []);
        Assert.True((await Coordinator().EnsureServingAsync("one", "default")).Succeeded);
        Assert.Null((await RowAsync(second))!.SupersededAtUtcTicks);

        // Every row not yet released is a retention root, open and superseded alike.
        var protectedIds = new[] { first, second, shared }.Select(material => material.Identity.ArtifactId).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(protectedIds, (await materials.ListMaterialRetentionRootIdsAsync()).Distinct().Order(StringComparer.Ordinal));

        // The release store lists only superseded rows at or before the cutoff, and releases one at the revision it read.
        var protections = new EfRuntimeKernelExecutableProtectionStore(context, access);
        var scope = access.Current.RequireScope();
        Assert.Empty((await protections.ListReleasableAsync(scope, clock.GetUtcNow().AddTicks(-1), null, 10)).Items);
        var listed = await protections.ListReleasableAsync(scope, clock.GetUtcNow(), null, 10);
        Assert.Null(listed.Next);
        var (candidate, revision) = Assert.Single(listed.Items);
        Assert.Equal(shared.Identity.ArtifactId, candidate);
        // A row that changed since it was read (an activation reopened it) is not released.
        Assert.False(await protections.TryReleaseAsync(scope, candidate, revision - 1, clock.GetUtcNow()));
        Assert.Null((await RowAsync(shared))!.ReleasedAtUtcTicks);
        Assert.True(await protections.TryReleaseAsync(scope, candidate, revision, clock.GetUtcNow()));
        Assert.Equal(clock.GetUtcNow().UtcTicks, (await RowAsync(shared))!.ReleasedAtUtcTicks);
        Assert.False(await protections.TryReleaseAsync(scope, candidate, revision, clock.GetUtcNow()));
        Assert.Empty((await protections.ListReleasableAsync(scope, clock.GetUtcNow(), null, 10)).Items);
        Assert.DoesNotContain(shared.Identity.ArtifactId, await materials.ListMaterialRetentionRootIdsAsync());
        // An open row is never listed, and activating a released artifact again reopens its row as a root.
        var threeSlot = Assert.IsType<WorkflowActivationSlot>(await authority.FindAsync("three", "default"));
        var threeAgain = await Coordinator().ActivateMaterialAsync(Command("three", shared, "three-again", threeSlot.Revision));
        Assert.True(threeAgain.Succeeded);
        // A failed activation can still empty the slot again, so the slot does not forget it here.
        Assert.Equal(EfRuntimeOperationalStoreSupport.Hash(shared.Identity.ArtifactId), await UnpublishedAsync("three"));
        Assert.Equal((null, null), ((await RowAsync(shared))!.SupersededAtUtcTicks, (await RowAsync(shared))!.ReleasedAtUtcTicks));
        Assert.Contains(shared.Identity.ArtifactId, await materials.ListMaterialRetentionRootIdsAsync());
        Assert.Empty((await protections.ListReleasableAsync(scope, clock.GetUtcNow(), null, 10)).Items);

        // A sweep pages in key order: with two superseded rows and a page of one, the cursor reaches the second.
        foreach (var (definition, material) in new[] { ("one", second), ("two", first) })
        {
            var current = Assert.IsType<WorkflowActivationSlot>(await authority.FindAsync(definition, "default"));
            Assert.True((await Coordinator().DeactivateMaterialAsync(new(definition, material, "default", WorkflowActivationSource.Publishing,
                current.Revision))).Succeeded);
        }
        var page1 = await protections.ListReleasableAsync(scope, clock.GetUtcNow(), null, 1);
        var page2 = await protections.ListReleasableAsync(scope, clock.GetUtcNow(), Assert.IsType<string>(page1.Next), 1);
        Assert.Null(page2.Next);
        var inKeyOrder = new[] { first.Identity.ArtifactId, second.Identity.ArtifactId }
            .OrderBy(EfRuntimeOperationalStoreSupport.Hash, StringComparer.Ordinal).ToArray();
        Assert.Equal(inKeyOrder, page1.Items.Concat(page2.Items).Select(item => item.ArtifactId));
        // A publish takes back a deletion that began after its lease ran out, and is refused when the deletion came first.
        clock.Advance(TimeSpan.FromMinutes(2));
        var late = await ModelAsync("late");
        clock.Advance(TimeSpan.FromMinutes(2));
        var now = clock.GetUtcNow();
        WorkflowActivationSlotRequest Late(string activation) => new("late", "default", activation, WorkflowActivationSource.Publishing, 0, now);
        async Task PrepareLateAsync(string activation)
        {
            await references.SaveAsync(Command("late", late, activation, 0).Reference with
            {
                SourceReferenceId = WorkflowActivationReferenceIdentity.Create(activation), ActivationId = activation,
                SlotId = WorkflowActivationSlotIdentity.Create("late", "default")
            });
            await bindings.PrepareActivationAsync(activation, []);
            await schedules.PrepareActivationAsync(activation, []);
        }
        await PrepareLateAsync("late-gone");
        await PrepareLateAsync("late-kept");
        var guard = Assert.IsType<WorkflowExecutableDeletionGuard>(
            await materials.TryBeginDeletionAsync(late.Identity.ArtifactId, "cleanup", now.AddMinutes(1), now));
        Assert.True((await activationSwitch.TryActivateAsync(Late("late-kept"))).Succeeded);
        Assert.False(await materials.DeleteAsync(guard, now));
        Assert.True(await materials.DeleteAsync(late.Identity.ArtifactId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => activationSwitch.TryActivateAsync(Late("late-gone") with { ExpectedRevision = 1 }).AsTask());
        Assert.Equal("late-kept", (await authority.FindAsync("late", "default"))!.ActiveActivationId);

        var forged = EfRuntimeOperationalStoreSupport.Encode("forged-artifact");
        await context.KernelExecutableProtections.ExecuteUpdateAsync(rows => rows.SetProperty(row => row.ArtifactId, forged));
        await Assert.ThrowsAsync<InvalidDataException>(() => materials.ListMaterialRetentionRootIdsAsync().AsTask());
    }

    private sealed class ThrowOnceObserver : IWorkflowTriggerIndexObserver
    {
        private bool _throw = true;
        public ValueTask OnTriggersIndexedAsync(WorkflowTriggerIndexSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            if (!_throw) return ValueTask.CompletedTask;
            _throw = false;
            throw new InvalidOperationException("Observer unavailable.");
        }
    }
}
