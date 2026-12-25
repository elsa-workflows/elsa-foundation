using System.Text.Json;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Testing;
using Elsa.Workflows.Runtime.Core.Configuration;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores.EfRuntimeOperationalStoreSupport;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

/// <summary>Deletes the workflow executables that nothing needs any more, and no other, on one provider database.</summary>
internal static class UnusedExecutableContract
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);

    /// <summary>One user of an executable at a time keeps it. Without a user it goes, with all its rows.</summary>
    internal static async Task KeepsWhatIsNeededAsync(Func<IInterceptor[], RuntimeDbContext> open)
    {
        var host = new Host("needed");
        await using var context = open([]);
        var materials = host.Materials(context);
        var child = Executable("child");
        await materials.SaveBatchAsync([child, Executable("parent", child)]);
        string[] needed = ["published", "unexpired", "protected", "pinned", "scheduled", "event", "superseded-event", "delivery", "failed-delivery", "unpublished"];
        string[] unneeded = ["plain", "retired", "expired", "released", "retired-schedule"];
        foreach (var id in needed.Concat(unneeded)) await materials.SaveAsync(Executable(id));
        var references = host.References(context);
        await references.SaveAsync(host.Reference("published"));
        await references.SaveAsync(host.Reference("parent"));
        await references.SaveAsync(host.Reference("unexpired") with { Scope = WorkflowExecutableReferenceScope.TestRun, ExpiresAt = Now.AddDays(1) });
        await references.SaveAsync(host.Reference("expired") with { Scope = WorkflowExecutableReferenceScope.TestRun, ExpiresAt = Now.AddMinutes(1) });
        await references.SaveAsync(host.Reference("retired") with { DeletedAt = Now });
        context.KernelExecutableProtections.Add(EfRuntimeKernelExecutableProtections.Create(context, host.Scope, "protected", 1));
        var released = EfRuntimeKernelExecutableProtections.Create(context, host.Scope, "released", 1);
        released.ReleasedAtUtcTicks = 2;
        context.KernelExecutableProtections.Add(released);
        context.KernelScheduleOccurrences.AddRange(host.Occurrence("scheduled", null), host.Occurrence("retired-schedule", 1));
        context.KernelEventPublications.AddRange(host.Publication("event", 1, true), host.Publication("superseded-event", 2, false));
        context.RuntimePostCommitOutbox.AddRange(host.Delivery("delivery"), host.Delivery("failed-delivery", failed: true));
        context.WorkflowActivationSlots.Add(host.EmptySlot("unpublished"));
        await context.SaveChangesAsync();
        var pin = new RuntimeKernelExecutablePin(new(host.Scope), host.Scope, "actor", Executable("pinned").Identity, "issued");
        var pins = new EfRuntimeKernelExecutablePinStore(context, host.Access, materials, host.Leases(materials), host.Clock);
        Assert.True(await pins.TryPinAsync([pin]));

        // An executable that was saved a moment ago is about to be published.
        Assert.Equal(0, await host.CleanAsync(context));
        host.Clock.Advance(TimeSpan.FromMinutes(6));
        // Smaller pages than there are executables, so the pass has to continue where a page ended.
        Assert.Equal(unneeded.Length, await host.CleanAsync(context, limit: 2));
        Assert.Equal(needed.Concat(["child", "parent"]).Order(), await host.StoredAsync(context));
        var gone = unneeded.Select(Hash).ToArray();
        Assert.Equal(0, await context.WorkflowExecutableCoordinations.CountAsync(row => gone.Contains(row.ArtifactIdHash)));
        Assert.Equal(0, await context.WorkflowExecutableSourceReferences.CountAsync(row => gone.Contains(row.ArtifactIdHash)));
        Assert.Equal(0, await context.KernelExecutableProtections.CountAsync(row => gone.Contains(row.ArtifactIdHash)));

        // A child stays as long as its parent, and goes in the pass after it.
        Assert.Equal(["parent"], await materials.ListCallersAsync("child"));
        Assert.True(await references.RetireAsync("reference-parent", host.Clock.GetUtcNow()));
        Assert.Equal(1, await host.CleanAsync(context));
        Assert.Empty(await materials.ListCallersAsync("child"));
        Assert.Equal(1, await host.CleanAsync(context));
        Assert.Equal(needed.Order(), await host.StoredAsync(context));

        Assert.True(await pins.TryReleaseAsync(pin, (_, _) => ValueTask.FromResult(RuntimeKernelExecutablePinProof.BirthRetired)));
        Assert.Equal(1, await host.CleanAsync(context));
        var scopeHash = Hash(host.Scope);
        await context.RuntimePostCommitOutbox.Where(row => row.ScopeKeyHash == scopeHash)
            .ExecuteUpdateAsync(row => row.SetProperty(value => value.ClaimableIsEligible, false)
                .SetProperty(value => value.Status, (int)RuntimePostCommitOutboxStatus.Delivered));
        Assert.Equal(2, await host.CleanAsync(context));
        Assert.Equal(needed.Except(["pinned", "delivery", "failed-delivery"]).Order(), await host.StoredAsync(context));
    }

    /// <summary>A save or a lease that comes between the start of a deletion and its end wins.</summary>
    internal static async Task YieldsToAPublishAsync(Func<IInterceptor[], RuntimeDbContext> open)
    {
        var host = new Host("yield");
        await using var context = open([]);
        await using var other = open([]);
        var materials = host.Materials(context);
        var child = Executable("child");
        await materials.SaveBatchAsync([child, Executable("again")]);
        host.Clock.Advance(TimeSpan.FromMinutes(6));

        foreach (var id in new[] { "again", "child" })
        {
            var now = host.Clock.GetUtcNow();
            var guard = Assert.IsType<WorkflowExecutableDeletionGuard>(await materials.TryBeginDeletionAsync(id, "cleanup", now.AddMinutes(1), now));
            // Saving the executable again, or a new parent of it, takes it back.
            await host.Materials(other).SaveAsync(id == "again" ? Executable("again") : Executable("new-parent", child));
            Assert.False(await materials.DeleteAsync(guard, now));
        }
        Assert.Equal(0, await host.CleanAsync(context));
        Assert.Equal(["again", "child", "new-parent"], await host.StoredAsync(context));

        host.Clock.Advance(TimeSpan.FromMinutes(6));
        var at = host.Clock.GetUtcNow();
        var lease = Assert.IsType<WorkflowExecutableRootWriteLease>(
            await host.Materials(other).TryAcquireRootWriteLeaseAsync("again", "publish", at.AddMinutes(1), at));
        Assert.Equal(1, await host.CleanAsync(context));
        await host.Materials(other).ReleaseRootWriteLeaseAsync(lease);
        Assert.Equal(["again", "child"], await host.StoredAsync(context));
    }

    /// <summary>An executable that is needed again after the cleanup chose it, and before it reserves it, stays.</summary>
    internal static async Task ChecksAgainAfterReservingAsync(Func<IInterceptor[], RuntimeDbContext> open)
    {
        var host = new Host("again");
        await using var other = open([]);
        var materials = host.Materials(other);
        await materials.SaveBatchAsync([Executable("published"), Executable("event"), Executable("saved"), Executable("unneeded")]);
        host.Clock.Advance(TimeSpan.FromMinutes(6));
        // The pass reads the accepted deliveries between choosing and reserving.
        var publish = new BeforeTableRead(RuntimePostCommitOutboxEfModule.TableName, async () =>
        {
            await host.Leases(materials).ExecuteAsync(Executable("published").Identity, "publish",
                token => host.References(other).SaveAsync(host.Reference("published"), token));
            other.KernelEventPublications.Add(host.Publication("event", 1, true));
            await other.SaveChangesAsync();
            await materials.SaveAsync(Executable("saved"));
        });

        await using var context = open([publish]);
        Assert.Equal(1, await host.CleanAsync(context));
        Assert.Equal(1, publish.Callbacks);
        Assert.Equal(["event", "published", "saved"], await host.StoredAsync(other));
        // Reserving it, even for a moment, would refuse the publish that follows a save.
        var saved = Hash("saved");
        Assert.Equal(2, await other.WorkflowExecutableCoordinations.Where(row => row.ArtifactIdHash == saved && row.ScopeKeyHash == Hash(host.Scope))
            .Select(row => row.Revision).SingleAsync());
    }

    /// <summary>One executable that cannot be deleted does not keep the others.</summary>
    internal static async Task GoesOnAfterAFailureAsync(Func<IInterceptor[], RuntimeDbContext> open)
    {
        var host = new Host("failure");
        await using var context = open([]);
        await host.Materials(context).SaveBatchAsync([Executable("first"), Executable("second"), Executable("third")]);
        host.Clock.Advance(TimeSpan.FromMinutes(6));
        var broken = Hash("second");
        await context.WorkflowExecutableCoordinations.Where(row => row.ArtifactIdHash == broken && row.ScopeKeyHash == Hash(host.Scope))
            .ExecuteUpdateAsync(row => row.SetProperty(value => value.ContentJson, "broken"));

        Assert.Equal(2, await host.CleanAsync(context));

        Assert.Equal(["second"], await host.StoredAsync(context));
        Assert.Contains("second", Assert.Single(host.Logs.Entries).Message, StringComparison.Ordinal);
    }

    /// <summary>An operator's retry of a failed delivery needs its executable again, and is refused when that is gone.</summary>
    internal static async Task YieldsToARetryAsync(Func<IInterceptor[], RuntimeDbContext> open)
    {
        var host = new Host("retry");
        await using var context = open([]);
        await using var other = open([]);
        var materials = host.Materials(context);
        await materials.SaveAsync(Executable("stored"));
        host.Clock.Advance(TimeSpan.FromMinutes(6));
        context.RuntimePostCommitOutbox.AddRange(host.Delivery("stored", failed: true), host.Delivery("gone", failed: true));
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var scope = new TriggerScope(new(host.Scope), "tenant");
        var triggers = new EfStandaloneTriggerStore(other, host.Access, host.Clock);
        await triggers.WriteAsync(scope, new("request", "fingerprint", "operator", null,
            new("trigger", "Trigger", "Test.Source", 1, JsonSerializer.SerializeToElement(new { }), 1, 1, 1, TriggerDesiredState.Paused,
                new(TriggerManagementKind.Provider, "source", true), Now, Now, "operator", "Trigger", hasActivated: true, tenantId: "tenant"), []));
        var deliveries = new EfRuntimeIngressDeliveryStore(other, triggers, new EfRuntimePostCommitOutboxStore(other, host.Access),
            new EfWorkflowActivationAuthority(other, host.Access), host.Materials(other), host.References(other), host.Leases(host.Materials(other)),
            host.Access, host.Clock, preparedStarts: new Starts(), recipients: new Starts());
        async Task<RuntimeIngressControlResult> RetryAsync(string id)
        {
            var item = Assert.Single((await deliveries.ListDeliveriesAsync(scope, new("trigger"))).Items, item =>
                item.SubscriptionDelivery.Recipients.Single().Material.ArtifactId == id);
            return await deliveries.ControlAsync(new(scope, item.OutboxItemId, item.SourceFingerprint, item.SubscriptionDelivery.SelectionFingerprint,
                "trigger", "operator", "retry-" + id, "retry-" + id, RuntimeIngressControlKind.RetryRecipients,
                [new("subscription", RuntimeIngressInspection.ProgressFingerprint(item.SubscriptionDelivery.Progress.Single()))])
                { ExpectedTriggerRevision = 1 });
        }

        var now = host.Clock.GetUtcNow();
        var guard = Assert.IsType<WorkflowExecutableDeletionGuard>(await materials.TryBeginDeletionAsync("stored", "cleanup", now.AddMinutes(1), now));
        Assert.Equal(RuntimePostCommitOutboxStatus.Pending, (await RetryAsync("stored")).Item.Status);
        Assert.False(await materials.DeleteAsync(guard, now));

        Assert.Equal("conflict", (await Assert.ThrowsAsync<TriggerOperationException>(() => RetryAsync("gone"))).Code);
        var failed = (int)RuntimePostCommitOutboxStatus.FailedFinal;
        Assert.Equal(1, await context.RuntimePostCommitOutbox.CountAsync(row => row.ScopeKeyHash == Hash(host.Scope) && row.Status == failed));
    }

    /// <summary>Two hosts clean while a third publishes executables that nothing needed until then. Every publish succeeds.</summary>
    internal static async Task PublishAndCleanupAtOnceAsync(Func<IInterceptor[], RuntimeDbContext> open)
    {
        const int count = 40;
        var host = new Host("race");
        await using (var seed = open([]))
            await host.Materials(seed).SaveBatchAsync(Enumerable.Range(0, count).Select(number => Executable($"workflow-{number:D2}")).ToArray());
        host.Clock.Advance(TimeSpan.FromMinutes(6));

        var publishing = Task.Run(async () =>
        {
            await using var context = open([]);
            var materials = host.Materials(context);
            // From the end: the cleanup goes by hash, so the two meet in no fixed order.
            for (var number = count - 1; number >= 0; number -= 2)
            {
                var executable = Executable($"workflow-{number:D2}");
                await materials.SaveAsync(executable);
                await host.Leases(materials).ExecuteAsync(executable.Identity, $"publish-{number}",
                    token => host.References(context).SaveAsync(host.Reference(executable.Identity.ArtifactId), token));
            }
        });
        async Task<int> CleanUntilPublishedAsync()
        {
            await using var context = open([]);
            var deleted = 0;
            do deleted += await host.CleanAsync(context, limit: 3); while (!publishing.IsCompleted);
            return deleted;
        }
        await Task.WhenAll(publishing, Task.Run(CleanUntilPublishedAsync), Task.Run(CleanUntilPublishedAsync));

        await using var check = open([]);
        await host.CleanAsync(check);
        Assert.Equal(Enumerable.Range(0, count).Where(number => number % 2 == 1).Select(number => $"workflow-{number:D2}"), await host.StoredAsync(check));
    }

    /// <summary>
    /// Delivered ones and event receipts go after a week, page by page. An operator can retry a failed one for a month. What still has to be
    /// delivered stays.
    /// </summary>
    internal static async Task DeletesOldDeliveriesAsync(Func<IInterceptor[], RuntimeDbContext> open)
    {
        var (host, other) = (new Host("deliveries"), new Host("other-tenant"));
        await using var context = open([]);
        var week = TimeSpan.FromDays(7);
        RuntimePostCommitOutboxEntity Delivery(Host tenant, string id, TimeSpan age, bool settled, bool failed = false)
        {
            var row = tenant.Delivery(id);
            (row.Id, row.RecordedAtUtcTicks, row.ClaimableIsEligible) = (tenant.Scope + id, (Now - age).UtcTicks, !settled);
            if (settled) row.Status = (int)(failed ? RuntimePostCommitOutboxStatus.FailedFinal : RuntimePostCommitOutboxStatus.Delivered);
            return row;
        }
        context.RuntimePostCommitOutbox.AddRange(
            Delivery(host, "old-1", week * 3, true), Delivery(host, "old-2", week * 2, true), Delivery(host, "old-3", week + TimeSpan.FromTicks(1), true),
            Delivery(host, "week", week, true), Delivery(host, "open", week * 3, false), Delivery(other, "old", week * 3, true),
            Delivery(host, "failed", week * 4, true, failed: true), Delivery(host, "failed-old", week * 5, true, failed: true));
        string Receipt(string name) => Hash(host.Scope + name);
        context.AuthoredEventCohorts.AddRange(new[] { (Receipt("old"), week * 2), (Receipt("new"), week) }.Select(row => new RuntimeAuthoredEventCohortEntity
        {
            Id = row.Item1, SourceFingerprint = Hash("source"), ContentJson = "{}", AcceptedAtUtcTicks = (Now - row.Item2).UtcTicks,
            SchemaVersion = RuntimeAuthoredEventCohortEfModule.SchemaVersion
        }));
        await context.SaveChangesAsync();

        var data = new EfUnusedRuntimeData(context, host.Access, host.Clock, host.Logs);
        Assert.True(await data.DeleteDeliveriesAsync(2, CancellationToken.None));
        Assert.False(await data.DeleteDeliveriesAsync(2, CancellationToken.None));

        var scopes = new[] { Hash(host.Scope), Hash(other.Scope) };
        Assert.Equal(new[] { host.Scope + "failed", host.Scope + "open", host.Scope + "week", other.Scope + "old" }.Order(StringComparer.Ordinal),
            (await context.RuntimePostCommitOutbox.Where(row => scopes.Contains(row.ScopeKeyHash)).Select(row => row.Id).ToArrayAsync()).Order(StringComparer.Ordinal));
        var receipts = new[] { Receipt("old"), Receipt("new") };
        Assert.Equal([Receipt("new")], await context.AuthoredEventCohorts.Where(row => receipts.Contains(row.Id)).Select(row => row.Id).ToArrayAsync());
    }

    private static WorkflowExecutable Executable(string id, params WorkflowExecutable[] children) =>
        new(new(id, "definition-" + id, "version-" + id, "1", "hash-" + id),
            new ExecutableNode("root", "authored", "test/activity", "1.0.0",
                new RuntimeActivityDescriptor("test", "1.0.0", JsonSerializer.SerializeToElement(new { })),
                new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>()),
            Now.AddYears(-1), new Dictionary<string, string>(),
            inputContract: null, dependencies: children.Select(child =>
                new WorkflowExecutableDependency(child.Identity.ArtifactId, child.Identity.ArtifactHash, ["root"])).ToArray(),
            incidentStrategy: IncidentStrategyBuiltIns.FaultReference);

    // The store asks for both before it accepts a command. A retry uses neither.
    private sealed class Starts : IRuntimePreparedStartAttemptProof, IRuntimePreparedStandaloneRecipient
    {
        public ValueTask<RuntimePreparedStartProof> ObserveAsync(TriggerScope scope, string actorReference, string issuance, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public bool Selects(RuntimeStandaloneIngressSource source, RuntimeSubscriptionRecipient recipient) => throw new NotSupportedException();

        public ValueTask<RuntimePostCommitOutboxItem> DeliverAsync(RuntimeDeliverySourceContext source, string recipientId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Host(string name)
    {
        internal string Scope { get; } = $"unused-{name}-{Guid.NewGuid():N}";
        internal FakeTimeProvider Clock { get; } = new(Now);
        internal RecordingLogger<EfUnusedRuntimeData> Logs { get; } = new();
        internal IPersistenceAccessContextAccessor Access => new ScopedAccess(new(Scope));

        internal EfWorkflowExecutableStore Materials(RuntimeDbContext context) => new(context, Access, Clock);
        internal EfWorkflowExecutableSourceReferenceStore References(RuntimeDbContext context) => new(context, Access, new AdmissionCodec(), Clock);
        internal WorkflowExecutableRootWriteLeaseManager Leases(IWorkflowExecutableStore materials) =>
            new(materials, Options.Create(new WorkflowExecutableGarbageCollectionOptions()), Clock);

        internal async Task<int> CleanAsync(RuntimeDbContext context, int limit = 100)
        {
            var store = new EfUnusedRuntimeData(context, Access, Clock, Logs);
            var (deleted, after) = (0, (string?)null);
            do
            {
                var page = await store.DeleteExecutablesAsync(after, limit, CancellationToken.None);
                deleted += page.Deleted;
                after = page.Next;
            } while (after is not null);
            return deleted;
        }

        internal async Task<string[]> StoredAsync(RuntimeDbContext context)
        {
            var scope = Hash(Scope);
            var ids = await context.WorkflowExecutables.AsNoTracking().Where(row => row.ScopeKeyHash == scope).Select(row => row.ArtifactId).ToArrayAsync();
            return ids.Select(Decode).Order(StringComparer.Ordinal).ToArray();
        }

        internal WorkflowExecutableSourceReference Reference(string id) => new("reference-" + id, id, "definition", "definition-" + id, "1",
            "definition-" + id, "version-" + id, "1", Now, Now, WorkflowExecutableReferenceScope.Published,
            ActivationId: null, SlotId: null);

        internal RuntimeKernelScheduleOccurrenceEntity Occurrence(string id, long? retiredAt) => new()
        {
            Id = Hash(Scope + id), ScopeKey = Encode(Scope), ScopeKeyHash = Hash(Scope), TenantKey = "tenant", TenantKeyHash = Hash("tenant"),
            ArtifactId = Encode(id), ContentJson = "{}", Revision = 1, RetiredAtUtcTicks = retiredAt
        };

        internal RuntimeKernelEventPublicationEntity Publication(string id, long ordinal, bool current) => new()
        {
            SlotHash = Hash(id), ScopeHash = Hash(Scope), TenantHash = Hash("tenant"), Revision = 1, InsertionOrdinal = ordinal,
            ArtifactId = id, ContentJson = "{}", Current = current
        };

        /// <summary>The slot of a workflow that was unpublished and can be restored.</summary>
        internal WorkflowActivationSlotEntity EmptySlot(string id) => new()
        {
            Id = Scope + id, ScopeKey = Encode(Scope), ScopeKeyHash = Hash(Scope), SlotId = Encode(id), SlotIdHash = Hash(id), SlotIdOrderKey = id,
            WorkflowDefinitionId = Encode(id), WorkflowDefinitionIdHash = Hash(id), WorkflowDefinitionIdOrderKey = id,
            SlotName = Encode("slot"), SlotNameHash = Hash("slot"), SlotNameOrderKey = "slot", ActiveActivationUniquenessKey = Hash("slot" + id),
            UnpublishedArtifactIdHash = Hash(id), ContentJson = "{}", SchemaVersion = RuntimeActivationSlotEfModule.SchemaVersion, Revision = 1
        };

        /// <summary>An event that was accepted and still has to start the executable, or failed to.</summary>
        internal RuntimePostCommitOutboxEntity Delivery(string id, bool failed = false)
        {
            var scope = new PersistenceScope(Scope);
            var (type, payload) = (new ValueTypeDescriptor("Test.Payload", schemaVersion: 1), JsonSerializer.SerializeToElement(new { }));
            var actor = new WorkflowExecutionAuthoritySnapshot("standalone-trigger", "actor");
            var source = new RuntimeStandaloneIngressSource(1, Now, scope, "tenant", new("partition"), "trigger", 1, 1,
                "Test.Source", id, RuntimeStandaloneIngressSource.ComputeRequestFingerprint(scope, "tenant", "trigger", "Test.Source",
                    id, type, payload, actor), type, payload, RuntimeIngressAdmissionPolicy.RequireAll, actor);
            var recipient = new RuntimeSubscriptionRecipient("subscription", "subscription", 1, 1, "definition", "slot", 1, "activation",
                Executable(id).Identity, new("reference", "Published", "publication", "1", "definition", "version", "1", "activation", "slot"),
                new string('a', 64), 1, 1, new Dictionary<string, JsonElement>(), actor, "tenant", source.Partition,
                new(1, scope, source.OutboxItemId, "subscription"));
            var item = RuntimePostCommitOutboxItem.CreateStandaloneIngress(source, new(1, source.OutboxItemId, source.Fingerprint, scope, [recipient], [],
                [new("subscription", RuntimeRecipientPhase.Pending)]));
            if (failed) item = new(item.StandaloneIngress, item.SubscriptionDelivery, RuntimePostCommitOutboxStatus.FailedFinal, null, 5);
            return RuntimePostCommitOutboxRow.ToEntity(item, Scope, RuntimePostCommitOutboxRow.RowId(Scope, item.OutboxItemId), 1,
                RuntimePostCommitOutboxEfModule.SchemaVersion);
        }

        private sealed class ScopedAccess(PersistenceScope scope) : IPersistenceAccessContextAccessor
        {
            public PersistenceAccessContext Current => PersistenceAccessContext.Scoped(scope);
        }
    }
}
