using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Configuration;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using AttemptOutcome = Elsa.Workflows.Runtime.Core.StandaloneTriggers.RuntimeScheduleAttemptOutcome;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

internal static partial class EngineScheduleOccurrenceContract
{
    private static readonly DateTimeOffset Now = new(2026, 10, 26, 1, 0, 0, TimeSpan.Zero);

    internal static async Task RunAsync(Func<RuntimeDbContext> open, Func<IInterceptor, RuntimeDbContext> intercepted)
    {
        const string slotName = "Blue";
        const string scheduleKey = "schedule:material-producer:node";
        const string node = "node";
        await using var context = open();
        var tenant = $"schedule-{Guid.NewGuid():N}";
        var scope = new TriggerScope(new PersistenceScope(tenant), tenant);
        var clock = new FakeTimeProvider(Now);
        var access = new Accessor(scope.Persistence);
        var artifacts = new EfWorkflowExecutableStore(context, access);
        var references = new EfWorkflowExecutableSourceReferenceStore(context, access, new Codec(), clock);
        var bindings = new EfWorkflowTriggerBindingStore(context, access);
        var authority = new EfWorkflowActivationAuthority(context, access);
        var activationSwitch = new EfWorkflowActivationSwitch(authority, bindings, references, access, clock, [],
            recurringScheduleStore: null, scheduleCutoverClock: CutoverClock(scope.Persistence, clock));
        var controls = new EfRuntimeScheduleControlStore(context, access);
        var store = Store(context, access, clock);
        ValueTask<AttemptOutcome> AcceptAsync(RuntimeScheduleOccurrence offer, DateTimeOffset? scheduleNow = null) =>
            store.AcceptOwnAsync(offer, _ => ValueTask.FromResult(scheduleNow ?? clock.GetUtcNow()));
        var first = new WorkflowExecutableIdentity("first-material", "material-producer", "material-v1", "1", "first-hash");
        var second = first with { ArtifactId = "replacement-material", DefinitionVersionId = "material-v2", ArtifactHash = "replacement-hash" };
        foreach (var identity in new[] { first, second }) await artifacts.SaveAsync(Executable(identity, node));

        async Task PrepareAsync(WorkflowExecutableIdentity identity, string activation, string name, string trigger = node,
            Dictionary<string, string>? metadata = null)
        {
            var slot = WorkflowActivationSlotIdentity.Create(identity.DefinitionId, name);
            var logicalKey = $"schedule:{identity.DefinitionId}:{trigger}";
            var key = RuntimeScheduleOccurrence.ReservationKey(logicalKey);
            await references.SaveAsync(new(WorkflowActivationReferenceIdentity.Create(activation), identity.ArtifactId,
                "definition", identity.DefinitionId, identity.ArtifactVersion, identity.DefinitionId, identity.DefinitionVersionId,
                identity.ArtifactVersion, Now, Now, WorkflowExecutableReferenceScope.Published,
                ActivationId: activation, SlotId: slot, TenantId: scope.TenantId));
            await bindings.PrepareActivationAsync(activation,
                [new(WorkflowTriggerBinding.BuildId(activation, identity.ArtifactId, trigger, key), identity.ArtifactId,
                    identity.DefinitionId, identity.ArtifactVersion, identity.ArtifactHash, trigger,
                    RuntimeScheduleOccurrence.ReservationType, key, null,
                    metadata ?? ClaimMetadata(logicalKey), Now, activation, slot, TriggerCardinality.ReservationOnly, false)]);
        }

        async Task<WorkflowActivationSlot> PublishAsync(WorkflowExecutableIdentity identity, string activation, long expectedRevision)
        {
            await PrepareAsync(identity, activation, slotName);
            var transition = await activationSwitch.TryActivateAsync(Request(activation, slotName, expectedRevision));
            Assert.True(transition.Succeeded);
            return transition.Slot;
        }

        WorkflowActivationSlotRequest Request(string activation, string slot, long revision) =>
            new(first.DefinitionId, slot, activation, WorkflowActivationSource.Publishing, revision, Now);

        var original = new RuntimeScheduleOccurrence(scope, scheduleKey, new string('A', 64), slotName,
            "schedule-a", 1, 1, "timer-a", Now, Now.AddMinutes(1), first, node, PinnedStart(first));
        await PublishAsync(first, original.ActivationId, 0);
        var exact = Assert.IsType<RuntimeScheduleControl>(await controls.FindAsync(scope, scheduleKey));
        Assert.Equal(new(scope, scheduleKey, first.DefinitionId, node, 1,
            new(WorkflowActivationSlotIdentity.Create(first.DefinitionId, slotName), slotName, original.ActivationId, 1,
                WorkflowActivationReferenceIdentity.Create(original.ActivationId), first, exact.Owner!.Continuity)), exact);
        Assert.Equal((Stimulus, clock.GetUtcNow()), (exact.Owner.Continuity.Stimulus, exact.Owner.Continuity.FoundationActivatedAt));
        Assert.Equal(AttemptOutcome.Retry, await AcceptAsync(original with { Due = Now.AddSeconds(1) }));
        var clockReads = 0;
        Assert.Equal(AttemptOutcome.Retry, await store.AcceptOwnAsync(original, _ => ValueTask.FromResult(++clockReads == 3 ? original.AcceptBefore : Now)));
        Assert.Empty(await store.ListPendingAsync(scope, null, 1));
        Assert.False(await context.EngineScheduleOccurrences.AnyAsync());

        await using var contenderContext = open();
        var contender = Store(contenderContext, access, clock);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var contenderTask = Task.Run(async () =>
        {
            await start.Task;
            return await contender.AcceptOwnAsync(original, _ => ValueTask.FromResult(Now));
        });
        start.SetResult();
        Assert.All(await Task.WhenAll(contenderTask, AcceptAsync(original).AsTask()), outcome => Assert.Equal(AttemptOutcome.Accepted, outcome));
        Assert.Single(await store.ListPendingAsync(scope, null, 2));
        await PublishAsync(second, "schedule-b", 1);
        var secondControl = Assert.IsType<RuntimeScheduleControl>(await controls.FindAsync(scope, scheduleKey));
        Assert.Equal(2, secondControl.Revision);
        Assert.Equal(second, secondControl.Owner?.Executable);
        Assert.Equal(AttemptOutcome.Refused, await AcceptAsync(original with { ArmGeneration = 2, TimerDeliveryId = "stale-timer" }));
        await Assert.ThrowsAsync<InvalidDataException>(() => AcceptAsync(original with { PinnedStart = PinnedStart(first, version: 2) }).AsTask());

        var replacement = original with { ActivationId = "schedule-b", PublicationRevision = 2, ArmGeneration = 2,
            TimerDeliveryId = "timer-b", Executable = second, PinnedStart = PinnedStart(second), Group = 2 };
        Assert.Equal(AttemptOutcome.Accepted, await AcceptAsync(replacement));
        // Another host may place the same occurrence elsewhere. What was accepted first is what every host delivers.
        Assert.Equal(AttemptOutcome.Accepted, await AcceptAsync(replacement with { Group = 1 }));
        Assert.Equal(AttemptOutcome.Retry, await AcceptAsync(replacement with { ArmGeneration = 3, TimerDeliveryId = "expired-timer" }, Now.AddMinutes(2)));
        await using var restarted = open();
        var relay = Store(restarted, access, clock);
        var pageOne = Assert.Single(await relay.ListPendingAsync(scope, null, 1));
        var pageTwo = Assert.Single(await relay.ListPendingAsync(scope, pageOne.Cursor, 1));
        Assert.Empty(await relay.ListPendingAsync(scope, pageTwo.Cursor, 1));
        Assert.Equal(pageTwo.Cursor, await relay.ReadPendingTailAsync(scope));
        Assert.Equal(pageOne, Assert.Single(await relay.ListPendingAsync(scope, null, pageOne.Cursor, 2)));
        Assert.Contains(original, new[] { pageOne.Occurrence, pageTwo.Occurrence });
        Assert.Contains(replacement, new[] { pageOne.Occurrence, pageTwo.Occurrence });

        var delayed = replacement with { ArmGeneration = 4, TimerDeliveryId = "delayed-commit",
            Due = Now.AddMinutes(-2), AcceptBefore = Now.AddSeconds(-1) };
        Assert.Equal(AttemptOutcome.Accepted, await AcceptAsync(delayed, Now.AddMinutes(-1)));
        Assert.Empty(await relay.ListPendingAsync(scope, pageTwo.Cursor, 1));
        Assert.Equal(delayed, Assert.Single(await relay.ListPendingAsync(scope, null, 1)).Occurrence);
        await relay.MarkMaterializedAsync(delayed, new string('D', 64));

        // A slot and its claims switch in one commit, so only a row edited by hand stops serving under a slot that still names it.
        var (claimScope, claimActivation) = (EfRelationalIdentity.Encode(tenant), EfRelationalIdentity.Encode(replacement.ActivationId));
        var storedClaim = context.WorkflowTriggerBindings.Where(row => row.ScopeKey == claimScope && row.ActivationId == claimActivation);
        var claimRow = await storedClaim.AsNoTracking().SingleAsync();
        var notServing = RuntimeArtifactJson.Serialize(RuntimeArtifactJson.Deserialize<WorkflowTriggerBinding>(claimRow.ContentJson) with { IsActive = false });
        Assert.Equal(1, await storedClaim.ExecuteUpdateAsync(set => set.SetProperty(row => row.IsActive, false).SetProperty(row => row.ContentJson, notServing)));
        Assert.Equal(AttemptOutcome.Retry, await AcceptAsync(replacement with { ArmGeneration = 5, TimerDeliveryId = "inactive-binding" }));
        Assert.Equal(1, await storedClaim.ExecuteUpdateAsync(set => set.SetProperty(row => row.IsActive, true).SetProperty(row => row.ContentJson, claimRow.ContentJson)));

        await PrepareAsync(first, "malformed-claim", "Malformed", metadata: ClaimMetadata("another-definition"));
        await Assert.ThrowsAsync<InvalidDataException>(() => activationSwitch.TryActivateAsync(Request("malformed-claim", "Malformed", 0)).AsTask());
        Assert.Null(await authority.FindAsync(first.DefinitionId, "Malformed"));
        // The engine records the digest of what a schedule fires on with every claim, so a claim or a stored owner without it is not the engine's.
        var withoutStimulus = new Dictionary<string, string> { [RuntimeScheduleControl.ScheduleKeyMetadata] = scheduleKey };
        var withInterval = new Dictionary<string, string>(withoutStimulus) { [RuntimeScheduleControl.ScheduleStimulusMetadata] = "PT1S" };
        foreach (var (activation, metadata) in new[] { ("claim-without-stimulus", withoutStimulus), ("claim-with-interval", withInterval) })
        {
            await PrepareAsync(first, activation, "Unclaimed", metadata: metadata);
            await Assert.ThrowsAsync<InvalidDataException>(() => activationSwitch.TryActivateAsync(Request(activation, "Unclaimed", 0)).AsTask());
            Assert.Null(await authority.FindAsync(first.DefinitionId, "Unclaimed"));
        }
        Assert.Equal(secondControl, await controls.FindAsync(scope, scheduleKey));
        var controlRow = (await context.EngineScheduleControls.AsNoTracking().ToListAsync()).Single(row =>
            RuntimeArtifactJson.Deserialize<RuntimeScheduleControl>(row.ContentJson).ScheduleKey == scheduleKey);
        var storedControl = context.EngineScheduleControls.Where(row => row.Id == controlRow.Id);
        var content = JsonNode.Parse(controlRow.ContentJson)!.AsObject();
        Assert.True(content["owner"]!.AsObject().Remove("continuity"));
        var withoutContinuity = content.ToJsonString();
        Assert.Equal(1, await storedControl.ExecuteUpdateAsync(set => set.SetProperty(row => row.ContentJson, withoutContinuity)));
        await Assert.ThrowsAsync<InvalidDataException>(() => controls.FindAsync(scope, scheduleKey).AsTask());
        Assert.Equal(1, await storedControl.ExecuteUpdateAsync(set => set.SetProperty(row => row.ContentJson, controlRow.ContentJson)));
        Assert.Equal(secondControl, await controls.FindAsync(scope, scheduleKey));

        await PrepareAsync(first, "lower-green", "Green");
        await PrepareAsync(second, "lower-other", "Other");
        var conflict = await Assert.ThrowsAsync<TriggerOperationException>(() => activationSwitch.TryActivateAsync(Request("lower-green", "Green", 0)).AsTask());
        Assert.Equal("route-conflict", conflict.Code);
        Assert.Equal(secondControl, await controls.FindAsync(scope, scheduleKey));

        Assert.True((await activationSwitch.TryDeactivateAsync(new(first.DefinitionId, slotName,
            WorkflowActivationSource.Publishing, 2, Now))).Succeeded);
        var released = secondControl with { Revision = 3, Owner = null };
        Assert.Equal(released, await controls.FindAsync(scope, scheduleKey));
        Assert.Equal(released, Assert.Single((await controls.ListAsync(scope, null, 1)).Items));
        var staleRelease = await activationSwitch.TryDeactivateAsync(new(first.DefinitionId, slotName, WorkflowActivationSource.Publishing, 2, Now));
        Assert.False(staleRelease.Succeeded);
        Assert.Equal(released, await controls.FindAsync(scope, scheduleKey));

        var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<WorkflowActivationSlot?> ContendAsync(string slot, string activation)
        {
            await using var contenderDb = open();
            var contenderSwitch = new EfWorkflowActivationSwitch(new EfWorkflowActivationAuthority(contenderDb, access),
                new EfWorkflowTriggerBindingStore(contenderDb, access), new EfWorkflowExecutableSourceReferenceStore(contenderDb, access, new Codec(), clock), access, clock, [],
                recurringScheduleStore: null, scheduleCutoverClock: CutoverClock(scope.Persistence, clock));
            await begin.Task;
            try
            {
                var result = await contenderSwitch.TryActivateAsync(Request(activation, slot, 0));
                return result.Succeeded ? result.Slot : throw new InvalidOperationException("The contender did not have its expected slot revision.");
            }
            catch (TriggerOperationException error) when (error.Code == "route-conflict") { return null; }
        }
        var attempts = new[] { ContendAsync("Green", "lower-green"), ContendAsync("Other", "lower-other") };
        begin.SetResult();
        var winningSlot = Assert.Single((await Task.WhenAll(attempts)).OfType<WorkflowActivationSlot>());
        Assert.Equal(1, winningSlot.Revision);
        var reclaimed = Assert.IsType<RuntimeScheduleControl>(await controls.FindAsync(scope, scheduleKey));
        Assert.Equal(4, reclaimed.Revision);
        Assert.Equal(winningSlot.SlotId, reclaimed.Owner?.SlotId);
        Assert.Equal(winningSlot.ActiveActivationId, reclaimed.Owner?.ActivationId);
        Assert.Equal(1, reclaimed.Owner?.PublicationRevision);
        Assert.False((await activationSwitch.TryDeactivateAsync(new(first.DefinitionId, slotName,
            WorkflowActivationSource.Publishing, 2, Now))).Succeeded);
        Assert.Equal(reclaimed, await controls.FindAsync(scope, scheduleKey));

        // An unrelated node advances its own revision and uses the same scoped paging path.
        await PrepareAsync(first, "separate-node", "Separate", "another-node");
        Assert.True((await activationSwitch.TryActivateAsync(Request("separate-node", "Separate", 0))).Succeeded);
        clock.Advance(TimeSpan.FromMinutes(2));
        var controlReads = new EfRuntimeScheduleControlStore(restarted, access);
        var desiredFirst = await controlReads.ListAsync(scope, null, 1);
        var desiredSecond = await controlReads.ListAsync(scope, Assert.IsType<string>(desiredFirst.Next), 1);
        Assert.Null(desiredSecond.Next);
        var controlTail = Assert.IsType<string>(await controlReads.ReadTailAsync(scope));
        Assert.Equal(Assert.Single(desiredSecond.Items), Assert.Single((await controlReads.ListAsync(scope, desiredFirst.Next, controlTail, 2)).Items));
        var boundedControl = await controlReads.ListAsync(scope, null, desiredFirst.Next!, 2);
        Assert.Equal(Assert.Single(desiredFirst.Items), Assert.Single(boundedControl.Items));
        Assert.Null(boundedControl.Next);
        Assert.Contains(reclaimed, desiredFirst.Items.Concat(desiredSecond.Items));
        Assert.Contains(desiredFirst.Items.Concat(desiredSecond.Items), control => control.TriggerNode == "another-node" && control.Revision == 1);
        Assert.Empty((await controlReads.ListAsync(scope with { TenantId = null }, null, 1)).Items);
        Assert.Null(await controlReads.ReadTailAsync(scope with { TenantId = null }));
        Assert.Null(await controlReads.FindAsync(scope with { TenantId = null }, scheduleKey));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            controlReads.ListAsync(scope with { TenantId = "another-tenant" }, null, 1).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            controlReads.ListAsync(scope with { Persistence = new("a-different-runtime") }, null, 1).AsTask());

        var actorReference = new string('B', 64);
        await relay.MarkMaterializedAsync(original, actorReference);
        await relay.MarkMaterializedAsync(original, actorReference);
        await Assert.ThrowsAsync<InvalidDataException>(() => relay.MarkMaterializedAsync(original, new string('C', 64)).AsTask());
        Assert.Equal(replacement, Assert.Single(await relay.ListPendingAsync(scope, null, 2)).Occurrence);
        Assert.Equal(AttemptOutcome.Accepted, await store.AcceptOwnAsync(original, _ => throw new InvalidOperationException("Replays need no schedule clock.")));
        Assert.Equal(new[] { first.ArtifactId, second.ArtifactId }, await KeptByAnOccurrenceAsync());

        async Task<string[]> KeptByAnOccurrenceAsync() =>
            [.. (await context.EngineScheduleOccurrences.Where(row => row.RetiredAtUtcTicks == null).Select(row => row.ArtifactId).Distinct().ToArrayAsync())
                .Select(EfRelationalIdentity.Decode).Order(StringComparer.Ordinal)];

        var openFirst = Assert.Single(await relay.ListMaterializedAsync(scope, null, 1));
        var openSecond = Assert.Single(await relay.ListMaterializedAsync(scope, openFirst.Cursor, 1));
        Assert.Empty(await relay.ListMaterializedAsync(scope, openSecond.Cursor, 1));
        Assert.Equal(openSecond.Cursor, await relay.ReadMaterializedTailAsync(scope));
        Assert.Equal(openFirst, Assert.Single(await relay.ListMaterializedAsync(scope, null, openFirst.Cursor, 2)));
        Assert.Equal(delayed, openFirst.Occurrence);
        Assert.Equal(original, openSecond.Occurrence);
        static ValueTask<bool> MustNotReadProof(RuntimeScheduleOccurrence _, string __, CancellationToken ___) =>
            throw new InvalidOperationException("This call cannot request a retirement proof.");
        await Assert.ThrowsAsync<InvalidDataException>(() => relay.TryRetireAsync(original, new string('C', 64), MustNotReadProof).AsTask());
        Assert.False(await relay.TryRetireAsync(original, actorReference, (_, _, _) => ValueTask.FromResult(false)));
        Assert.Contains(first.ArtifactId, await KeptByAnOccurrenceAsync());
        Assert.True(await relay.TryRetireAsync(original, actorReference, (proofOccurrence, proofReference, _) =>
        {
            Assert.Equal(original, proofOccurrence);
            Assert.Equal(actorReference, proofReference);
            return ValueTask.FromResult(true);
        }));
        Assert.Equal(delayed, Assert.Single(await relay.ListMaterializedAsync(scope, null, 2)).Occurrence);
        Assert.Equal(second.ArtifactId, Assert.Single(await KeptByAnOccurrenceAsync()));
        var retired = await context.EngineScheduleOccurrences.AsNoTracking().SingleAsync(row => row.ActorReference == actorReference);
        Assert.NotNull(retired.RetiredAtUtcTicks);
        Assert.Empty(retired.ArtifactId);
        Assert.DoesNotContain("PinnedStart", retired.ContentJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(first.ArtifactId, retired.ContentJson);
        Assert.True(await relay.TryRetireAsync(original, actorReference, MustNotReadProof));
        Assert.Equal(AttemptOutcome.Accepted, await store.AcceptOwnAsync(original with { Group = 1 }, _ => throw new InvalidOperationException("Retired replays need no schedule clock.")));
        Assert.Equal(AttemptOutcome.Accepted, await store.AcceptOwnAsync(original,
            original.AcceptBefore.AddMinutes(3), _ => throw new InvalidOperationException("Old retirement receipts replay across attempt renewal.")));
        await relay.MarkMaterializedAsync(original, actorReference);
        await Assert.ThrowsAsync<InvalidDataException>(() => AcceptAsync(original with { PinnedStart = PinnedStart(first, version: 2) }).AsTask());
        Assert.Equal(3, await context.EngineScheduleOccurrences.CountAsync());

        var owner = reclaimed.Owner!;
        var outage = original with
        {
            SlotName = winningSlot.SlotName, ActivationId = owner.ActivationId, PublicationRevision = owner.PublicationRevision,
            ArmGeneration = 10, TimerDeliveryId = "outage-timer", Executable = owner.Executable, PinnedStart = PinnedStart(owner.Executable)
        };
        var recoveredAt = outage.AcceptBefore.AddMinutes(3);
        var recoveryDeadline = recoveredAt.AddMinutes(1);
        clock.Advance(recoveredAt - clock.GetUtcNow());
        Assert.Equal(AttemptOutcome.Retry, await store.AcceptOwnAsync(outage, outage.AcceptBefore,
            _ => ValueTask.FromResult(recoveredAt)));
        var renewedReadCount = 0;
        Assert.Equal(AttemptOutcome.Retry, await store.AcceptOwnAsync(outage, recoveryDeadline,
            _ => ValueTask.FromResult(++renewedReadCount == 3 ? recoveryDeadline : recoveredAt)));
        Assert.DoesNotContain(await relay.ListPendingAsync(scope, null, 10), item => item.Occurrence == outage);
        Assert.Equal(AttemptOutcome.Accepted, await store.AcceptOwnAsync(outage, recoveryDeadline,
            _ => ValueTask.FromResult(recoveredAt)));
        var accepted = Assert.Single(await relay.ListPendingAsync(scope, null, 10), item => item.Occurrence == outage);
        Assert.Equal(recoveredAt.UtcTicks, accepted.Cursor.AcceptedAtUtcTicks);
        Assert.Equal(AttemptOutcome.Accepted, await store.AcceptOwnAsync(outage, recoveryDeadline.AddMinutes(1),
            _ => throw new InvalidOperationException("A renewed accepted occurrence replays without reading the clock.")));
        var outageActor = new string('E', 64);
        await relay.MarkMaterializedAsync(outage, outageActor);
        Assert.True(await relay.TryRetireAsync(outage, outageActor, (proofOccurrence, proofReference, _) =>
        {
            Assert.Equal(outage, proofOccurrence);
            Assert.Equal(outageActor, proofReference);
            return ValueTask.FromResult(true);
        }));
        Assert.Equal(AttemptOutcome.Accepted, await store.AcceptOwnAsync(outage, recoveryDeadline.AddMinutes(2),
            _ => throw new InvalidOperationException("A renewed retired occurrence replays without reading the clock.")));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.AcceptOwnAsync(outage with { Due = outage.Due.AddSeconds(1) },
            recoveryDeadline, _ => ValueTask.FromResult(recoveredAt)).AsTask());
        Assert.Equal(4, await context.EngineScheduleOccurrences.CountAsync());

        var firstRetiredAt = new DateTimeOffset(retired.RetiredAtUtcTicks!.Value, TimeSpan.Zero);
        Assert.Equal(0, await relay.DeleteRetiredAsync(scope, firstRetiredAt, 10));
        Assert.Equal(1, await relay.DeleteRetiredAsync(scope, clock.GetUtcNow().AddTicks(1), 1));
        Assert.False(await context.EngineScheduleOccurrences.AnyAsync(row => row.ActorReference == actorReference));
        Assert.Equal(1, await relay.DeleteRetiredAsync(scope, clock.GetUtcNow().AddTicks(1), 10));
        Assert.Equal(0, await relay.DeleteRetiredAsync(scope, clock.GetUtcNow().AddTicks(1), 10));
        Assert.All(await context.EngineScheduleOccurrences.AsNoTracking().ToListAsync(), row => Assert.Null(row.RetiredAtUtcTicks));
        Assert.Equal(2, await context.EngineScheduleOccurrences.CountAsync());

        Assert.Equal(replacement, Assert.Single(await relay.ListPendingAsync(scope, null, 10)).Occurrence);
        Assert.True(await relay.SkipAsync(replacement));
        Assert.False(await relay.SkipAsync(replacement));
        Assert.Empty(await relay.ListPendingAsync(scope, null, 10));
        Assert.Equal(AttemptOutcome.Accepted, await store.AcceptOwnAsync(replacement, _ => throw new InvalidOperationException("Skipped replays need no schedule clock.")));
        // Another host that was already starting the run wins, so that its executable stays pinned.
        await relay.MarkMaterializedAsync(replacement, new string('9', 64));
        await relay.SkipAsync(replacement);
        Assert.Contains(await relay.ListMaterializedAsync(scope, null, 10), item => item.Occurrence == replacement);

        await CheckDefaultAliasHandoffAsync(open);
        await CheckControlScanAsync(open, intercepted);
        await CheckPublicationHandoffAsync(open);
    }

    private static readonly string Stimulus = new('5', 64);

    /// <summary>What the engine records with a schedule claim: its logical key, and the digest of its interval or expression.</summary>
    private static Dictionary<string, string> ClaimMetadata(string key) => new()
    {
        [RuntimeScheduleControl.ScheduleKeyMetadata] = key,
        [RuntimeScheduleControl.ScheduleStimulusMetadata] = Stimulus
    };

    private static WorkflowScheduleCutoverClock CutoverClock(PersistenceScope scope, TimeProvider clock) =>
        new(scope, _ => ValueTask.FromResult(clock.GetUtcNow().ToUnixTimeMilliseconds()));

    private static async Task CheckDefaultAliasHandoffAsync(Func<RuntimeDbContext> open)
    {
        const string defaultTenant = PersistenceScope.DefaultValue;
        const string definition = "default-alias-timer";
        const string node = "timer";
        const string slotName = "Blue";
        const string key = "schedule:default-alias-timer:timer";
        var unqualified = new TriggerScope(new(defaultTenant), null);
        var named = unqualified with { TenantId = defaultTenant };
        var access = new Accessor(unqualified.Persistence);
        var clock = new FakeTimeProvider(Now);
        var identity = new WorkflowExecutableIdentity("default-alias-artifact", definition, "v1", "1", "default-alias-hash");
        var slot = WorkflowActivationSlotIdentity.Create(definition, slotName);
        var claim = RuntimeScheduleOccurrence.ReservationKey(key);
        await using var context = open();
        var artifacts = new EfWorkflowExecutableStore(context, access);
        var references = new EfWorkflowExecutableSourceReferenceStore(context, access, new Codec(), clock);
        var bindings = new EfWorkflowTriggerBindingStore(context, access);
        var authority = new EfWorkflowActivationAuthority(context, access);
        var activationSwitch = new EfWorkflowActivationSwitch(authority, bindings, references, access, clock, [],
            recurringScheduleStore: null, scheduleCutoverClock: CutoverClock(unqualified.Persistence, clock));
        var claims = new EfIngressReservationStore(context, access);
        await artifacts.SaveAsync(Executable(identity, node));

        var physicalScope = EfRuntimeOperationalStoreSupport.Hash(defaultTenant);
        string? rowId = null;
        var aliases = new[] { unqualified, named, unqualified };
        for (var i = 0; i < aliases.Length; i++)
        {
            var exact = aliases[i];
            var activation = $"default-alias-{i + 1}";
            var sourceReferenceId = WorkflowActivationReferenceIdentity.Create(activation);
            await references.SaveAsync(new(sourceReferenceId, identity.ArtifactId, "definition", definition, identity.ArtifactVersion,
                definition, identity.DefinitionVersionId, identity.ArtifactVersion, Now, Now, WorkflowExecutableReferenceScope.Published,
                ActivationId: activation, SlotId: slot, TenantId: exact.TenantId));
            await bindings.PrepareActivationAsync(activation,
                [new(WorkflowTriggerBinding.BuildId(activation, identity.ArtifactId, node, claim), identity.ArtifactId,
                    definition, identity.ArtifactVersion, identity.ArtifactHash, node, RuntimeScheduleOccurrence.ReservationType,
                    claim, null, ClaimMetadata(key), Now, activation, slot, TriggerCardinality.ReservationOnly, false)]);
            Assert.True((await activationSwitch.TryActivateAsync(new(definition, slotName, activation,
                WorkflowActivationSource.Publishing, i, Now))).Succeeded);

            await using var restarted = open();
            var reader = new EfRuntimeScheduleControlStore(restarted, access);
            var continuity = (await reader.FindAsync(unqualified, key))!.Owner!.Continuity;
            Assert.Equal(Stimulus, continuity.Stimulus);
            var expected = new RuntimeScheduleControl(exact, key, definition, node, i + 1,
                new(slot, slotName, activation, i + 1, sourceReferenceId, identity, continuity));
            Assert.Equal(expected, await reader.FindAsync(unqualified, key));
            Assert.Equal(expected, await reader.FindAsync(named, key));
            Assert.Equal(expected, Assert.Single((await reader.ListAsync(unqualified, null, 1)).Items));
            Assert.Equal(expected, Assert.Single((await reader.ListAsync(named, null, 1)).Items));
            var physicalId = await restarted.EngineScheduleControls.Where(row => row.ScopeKeyHash == physicalScope).Select(row => row.Id).SingleAsync();
            rowId ??= physicalId;
            Assert.Equal(rowId, physicalId);
            Assert.NotNull(await claims.FindAsync(exact, RuntimeScheduleOccurrence.ReservationType, claim));
            Assert.Null(await claims.FindAsync(exact.TenantId is null ? named : unqualified, RuntimeScheduleOccurrence.ReservationType, claim));
        }
    }

    private static async Task CheckPublicationHandoffAsync(Func<RuntimeDbContext> open)
    {
        const string definition = "repub-timer";
        const string node = "timer";
        const string slotName = "Blue";
        const string key = "schedule:repub-timer:timer";
        const string firstActivation = "repub-first";
        const string finalActivation = "repub-final";
        var unqualified = new TriggerScope(new(PersistenceScope.DefaultValue), null);
        var named = unqualified with { TenantId = PersistenceScope.DefaultValue };
        var access = new Accessor(unqualified.Persistence);
        var clock = new FakeTimeProvider(Now);
        var first = new WorkflowExecutableIdentity("repub-v1", definition, "v1", "1", "hash-v1");
        var next = new WorkflowExecutableIdentity("repub-v2", definition, "v2", "2", "hash-v2");
        var final = new WorkflowExecutableIdentity("repub-v3", definition, "v3", "3", "hash-v3");
        var slot = WorkflowActivationSlotIdentity.Create(definition, slotName);
        var claim = RuntimeScheduleOccurrence.ReservationKey(key);
        var stimulus = new string('A', 64);
        await using var context = open();
        var artifacts = new EfWorkflowExecutableStore(context, access);
        var references = new EfWorkflowExecutableSourceReferenceStore(context, access, new Codec(), clock);
        var bindings = new EfWorkflowTriggerBindingStore(context, access);
        var authority = new EfWorkflowActivationAuthority(context, access);
        string? expectedStagedActivation = null;
        var failClock = false;
        var clockReads = 0;
        var boundClock = new WorkflowScheduleCutoverClock(unqualified.Persistence, async token =>
        {
            Assert.NotNull(context.Database.CurrentTransaction);
            Assert.Equal(expectedStagedActivation, (await authority.FindAsync(definition, slotName, token))?.ActiveActivationId);
            clockReads++;
            if (failClock) throw new InvalidOperationException("The Foundation clock is unavailable.");
            return clock.GetUtcNow().ToUnixTimeMilliseconds();
        });
        var activationSwitch = new EfWorkflowActivationSwitch(authority, bindings, references, access, clock, [],
            recurringScheduleStore: null, scheduleCutoverClock: boundClock);
        var controls = new EfRuntimeScheduleControlStore(context, access);
        var store = Store(context, access, clock);
        foreach (var identity in new[] { first, next, final }) await artifacts.SaveAsync(Executable(identity, node));

        var initial = await Publish(first, firstActivation, 0, unqualified, stimulus);
        var original = new RuntimeScheduleOccurrence(unqualified, key, new string('F', 64), slotName, firstActivation, 1,
            1, "won-first", Now, Now.AddMinutes(1), first, node, PinnedStart(first));
        var earlyRef = new string('D', 64);
        Assert.Equal(AttemptOutcome.Accepted, await store.AcceptOwnAsync(original, ReadClock));
        await store.MarkMaterializedAsync(original, earlyRef);
        Assert.True(await store.TryRetireAsync(original, earlyRef, Confirm));
        var due = original with { ArmGeneration = 2, TimerDeliveryId = "preserved-due", Due = Now.AddSeconds(2) };
        var future = due with { ArmGeneration = 3, TimerDeliveryId = "future-at-first-cutover", Due = Now.AddSeconds(7) };

        clock.Advance(TimeSpan.FromSeconds(5));
        failClock = true;
        var originalCutoverId = EfRuntimeScheduleControlStore.CutoverId(unqualified.Persistence, slot, 1, initial.Stamp);
        var originalCutover = context.EngineScheduleCutovers.Where(row => row.Id == originalCutoverId);
        var clockRefusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Publish(next, "repub-no-clock", 1, named, stimulus));
        Assert.Equal("The Foundation clock is unavailable.", clockRefusal.Message);
        Assert.Equal(firstActivation, (await authority.FindAsync(definition, slotName))?.ActiveActivationId);
        Assert.Equal(initial, (await controls.FindAsync(unqualified, key))!.Owner!.Continuity);
        Assert.False(await originalCutover.AnyAsync());
        failClock = false;
        var middle = await Publish(next, "repub-middle", 1, named, stimulus);
        Assert.Equal(initial.Stamp, middle.Stamp);
        Assert.Equal(Now.AddSeconds(5), middle.FoundationActivatedAt);
        clock.Advance(TimeSpan.FromSeconds(5));
        var latest = await Publish(final, finalActivation, 2, named, stimulus);
        Assert.Equal(initial.Stamp, latest.Stamp);
        Assert.Equal(Now.AddSeconds(10), latest.FoundationActivatedAt);
        Assert.Equal(4, clockReads);
        var storedCutover = await originalCutover.AsNoTracking().SingleAsync();
        Assert.Equal(middle.FoundationActivatedAt.UtcTicks, storedCutover.ActivatedAtUtcTicks);
        Assert.Equal(1, await originalCutover.ExecuteUpdateAsync(set => set.SetProperty(row => row.SchemaVersion, "0.9.0")));
        await Assert.ThrowsAsync<EfSchemaVersionSkewException>(() =>
            store.HandoffOwnAsync(due, Successor(due), latest.Stamp, due.AcceptBefore, ReadClock).AsTask());
        Assert.Equal(1, await originalCutover.ExecuteUpdateAsync(set => set.SetProperty(row => row.SchemaVersion, storedCutover.SchemaVersion)));

        Assert.Equal(AttemptOutcome.Refused,
            await store.AcceptOwnAsync(due, due.AcceptBefore, ReadClock));
        Assert.Equal(AttemptOutcome.Refused,
            await store.HandoffOwnAsync(future, Successor(future), latest.Stamp, future.AcceptBefore, ReadClock));
        Assert.Equal(AttemptOutcome.Accepted,
            await store.HandoffOwnAsync(original, Successor(original), latest.Stamp, original.AcceptBefore, NoClock));
        Assert.Empty(await store.ListPendingAsync(named, null, 10));

        clock.Advance(TimeSpan.FromMinutes(2));
        var renewedDeadline = clock.GetUtcNow().AddMinutes(1);
        var alternate = final with { DefinitionId = "alternate-canonical-source", DefinitionVersionId = "alternate-v3" };
        var selected = Successor(due) with { PinnedStart = PinnedStart(alternate) };
        await Assert.ThrowsAsync<ArgumentException>(() => store.TryHandoffAsync(due, selected, final, latest.Stamp,
            renewedDeadline, ReadClock).AsTask());
        var equivalentToken = JsonSerializer.Serialize(final, new JsonSerializerOptions { WriteIndented = true });
        var noncanonical = selected with { PinnedStart = PinnedStart(equivalentToken) };
        await Assert.ThrowsAsync<ArgumentException>(() => store.TryAcceptAsync(noncanonical, final, renewedDeadline, ReadClock).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => store.TryHandoffAsync(due, noncanonical, final, latest.Stamp,
            renewedDeadline, ReadClock).AsTask());

        // Use real leases for the same artifact to exercise the database fence independently of lease preflight.
        var independentlyGranted = Store(context, access, clock, inner => new ArtifactOnlyLeaseManager(inner, final));
        var fresh = selected with { ArmGeneration = 4, TimerDeliveryId = "wrong-canonical-root" };
        var freshRefusal = await Assert.ThrowsAsync<WorkflowExecutableDependencyGraphException>(() => independentlyGranted
            .TryAcceptAsync(fresh, alternate, renewedDeadline, ReadClock).AsTask());
        var handoffRefusal = await Assert.ThrowsAsync<WorkflowExecutableDependencyGraphException>(() => independentlyGranted
            .TryHandoffAsync(due, selected, alternate, latest.Stamp, renewedDeadline, ReadClock).AsTask());
        Assert.Equal(WorkflowExecutableDependencyGraphFailureKind.ConflictingIdentity, freshRefusal.Kind);
        Assert.Equal(WorkflowExecutableDependencyGraphFailureKind.ConflictingIdentity, handoffRefusal.Kind);
        Assert.Empty(await store.ListPendingAsync(named, null, 10));

        Assert.Equal(AttemptOutcome.Accepted,
            await store.HandoffOwnAsync(due, Successor(due) with { Group = 1 }, latest.Stamp, renewedDeadline, ReadClock));
        // A host that places the same occurrence elsewhere gets the answer of the first attempt, and doesn't move it.
        await HandOffElsewhereAsync();
        Assert.Empty(await store.ListPendingAsync(unqualified, null, 10));
        var accepted = Assert.Single(await store.ListPendingAsync(named, null, 10)).Occurrence;
        Assert.NotNull(accepted.Origin);
        Assert.Equal(1, accepted.Group);
        Assert.Equal(due.Id, accepted.Id);
        Assert.Equal(named, accepted.Scope);
        Assert.Equal(final, accepted.Executable);
        Assert.Equal(due.Due, accepted.Due);
        Assert.Equal(due.AcceptBefore, accepted.AcceptBefore);
        Assert.Equal(AttemptOutcome.Accepted, await store.AcceptOwnAsync(due, NoClock));

        var newRef = new string('F', 64);
        await store.MarkMaterializedAsync(accepted, newRef);
        Assert.True(await store.TryRetireAsync(accepted, newRef, Confirm));
        var retired = await context.EngineScheduleOccurrences.AsNoTracking().SingleAsync(row => row.ActorReference == newRef);
        Assert.DoesNotContain("PinnedStart", retired.ContentJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(final.ArtifactId, retired.ContentJson);
        Assert.Equal(AttemptOutcome.Accepted, await store.AcceptOwnAsync(due, NoClock));
        await HandOffElsewhereAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => store.AcceptOwnAsync(due with { PinnedStart = PinnedStart(first, version: 2) }, NoClock).AsTask());

        var changed = await Publish(next, "repub-changed", 3, named, new string('B', 64));
        Assert.NotEqual(initial.Stamp, changed.Stamp);
        var changedOffer = Successor(future) with { ActivationId = "repub-changed", PublicationRevision = 4, Executable = next, PinnedStart = PinnedStart(next) };
        Assert.Equal(AttemptOutcome.Refused,
            await store.HandoffOwnAsync(future, changedOffer, changed.Stamp, renewedDeadline, ReadClock));
        Assert.True((await activationSwitch.TryDeactivateAsync(new(definition, slotName, WorkflowActivationSource.Publishing,
            4, clock.GetUtcNow()))).Succeeded);
        Assert.Null((await controls.FindAsync(unqualified, key))!.Owner);
        var reclaimed = await Publish(final, "repub-restored", 5, named, stimulus);
        Assert.NotEqual(initial.Stamp, reclaimed.Stamp);
        var restoredOffer = Successor(future) with { ActivationId = "repub-restored", PublicationRevision = 6 };
        Assert.Equal(AttemptOutcome.Refused,
            await store.HandoffOwnAsync(future, restoredOffer, reclaimed.Stamp, renewedDeadline, ReadClock));
        Assert.Empty(await store.ListPendingAsync(named, null, 10));
        Assert.Equal(AttemptOutcome.Accepted, await store.AcceptOwnAsync(due, NoClock));

        async Task HandOffElsewhereAsync() => Assert.Equal(AttemptOutcome.Accepted, await store.HandoffOwnAsync(due with { Group = 2 },
            Successor(due) with { Group = 2 }, latest.Stamp, renewedDeadline, NoClock));
        RuntimeScheduleOccurrence Successor(RuntimeScheduleOccurrence offer) =>
            offer with { Scope = named, ActivationId = finalActivation, PublicationRevision = 3, Executable = final, PinnedStart = PinnedStart(final) };
        ValueTask<DateTimeOffset> ReadClock(CancellationToken _) => ValueTask.FromResult(clock.GetUtcNow());
        static ValueTask<DateTimeOffset> NoClock(CancellationToken _) => throw new InvalidOperationException("An immutable replay does not need a clock.");
        static ValueTask<bool> Confirm(RuntimeScheduleOccurrence _, string __, CancellationToken ___) => ValueTask.FromResult(true);

        async Task<RuntimeScheduleContinuity> Publish(WorkflowExecutableIdentity identity, string activation, long expected,
            TriggerScope scope, string selectedStimulus)
        {
            await references.SaveAsync(new(WorkflowActivationReferenceIdentity.Create(activation), identity.ArtifactId,
                "definition", definition, identity.ArtifactVersion, definition, identity.DefinitionVersionId,
                identity.ArtifactVersion, clock.GetUtcNow(), clock.GetUtcNow(), WorkflowExecutableReferenceScope.Published,
                ActivationId: activation, SlotId: slot, TenantId: scope.TenantId));
            await bindings.PrepareActivationAsync(activation,
                [new(WorkflowTriggerBinding.BuildId(activation, identity.ArtifactId, node, claim), identity.ArtifactId,
                    definition, identity.ArtifactVersion, identity.ArtifactHash, node, RuntimeScheduleOccurrence.ReservationType, claim, null,
                    new Dictionary<string, string>
                    {
                        [RuntimeScheduleControl.ScheduleKeyMetadata] = key,
                        [RuntimeScheduleControl.ScheduleStimulusMetadata] = selectedStimulus
                    }, clock.GetUtcNow(), activation, slot, TriggerCardinality.ReservationOnly, false)]);
            expectedStagedActivation = activation;
            var processTime = clock.GetUtcNow().AddMinutes(-10);
            var result = await activationSwitch.TryActivateAsync(new(definition, slotName, activation, WorkflowActivationSource.Publishing,
                expected, processTime));
            Assert.True(result.Succeeded);
            Assert.Equal(processTime, result.Slot.UpdatedAt);
            return (await controls.FindAsync(scope, key))!.Owner!.Continuity;
        }
    }

    private static WorkflowExecutable Executable(WorkflowExecutableIdentity identity, string node) => new(identity,
        new ExecutableNode(node, "authored", "test/activity", "1.0.0",
            new RuntimeActivityDescriptor("test", "1.0.0", JsonSerializer.SerializeToElement(new { })),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>()),
        Now, new Dictionary<string, string>(),
        incidentStrategy: IncidentStrategyBuiltIns.FaultReference);

    /// <summary>A start that selects <paramref name="material"/>. <paramref name="version"/> only makes two starts differ.</summary>
    private static string PinnedStart(WorkflowExecutableIdentity material, int version = 1) => PinnedStart(JsonSerializer.Serialize(material), version);

    private static string PinnedStart(string selection, int version = 1) => JsonSerializer.Serialize(new
    {
        TypeData = JsonSerializer.Serialize(new { ExecutableSelection = selection }),
        Version = version
    });

    /// <summary>Offers an occurrence whose start selects the offer's own executable, within the offer's own deadline.</summary>
    private static ValueTask<AttemptOutcome> AcceptOwnAsync(this EfRuntimeScheduleOccurrenceStore store, RuntimeScheduleOccurrence offer,
        Func<CancellationToken, ValueTask<DateTimeOffset>> readClock) => store.AcceptOwnAsync(offer, offer.AcceptBefore, readClock);

    private static ValueTask<AttemptOutcome> AcceptOwnAsync(this EfRuntimeScheduleOccurrenceStore store, RuntimeScheduleOccurrence offer,
        DateTimeOffset attemptDeadline, Func<CancellationToken, ValueTask<DateTimeOffset>> readClock) =>
        store.TryAcceptAsync(offer, offer.Executable, attemptDeadline, readClock);

    /// <summary>Carries a timer to a successor whose start selects the successor's own executable.</summary>
    private static ValueTask<AttemptOutcome> HandoffOwnAsync(this EfRuntimeScheduleOccurrenceStore store, RuntimeScheduleOccurrence origin,
        RuntimeScheduleOccurrence successor, string continuity, DateTimeOffset attemptDeadline, Func<CancellationToken, ValueTask<DateTimeOffset>> readClock) =>
        store.TryHandoffAsync(origin, successor, successor.Executable, continuity, attemptDeadline, readClock);

    private static EfRuntimeScheduleOccurrenceStore Store(RuntimeDbContext context, Accessor access, TimeProvider clock,
        Func<IWorkflowExecutableRootWriteLeaseManager, IWorkflowExecutableRootWriteLeaseManager>? wrapLeases = null)
    {
        var artifacts = new EfWorkflowExecutableStore(context, access);
        var leases = new WorkflowExecutableRootWriteLeaseManager(artifacts,
            Options.Create(new WorkflowExecutableGarbageCollectionOptions()), clock);
        return new(context, access, artifacts, new EfWorkflowExecutableSourceReferenceStore(context, access, new Codec(), clock),
            new EfWorkflowTriggerBindingStore(context, access), wrapLeases?.Invoke(leases) ?? leases, clock);
    }

    private sealed class ArtifactOnlyLeaseManager(IWorkflowExecutableRootWriteLeaseManager inner, WorkflowExecutableIdentity physical)
        : IWorkflowExecutableRootWriteLeaseManager
    {
        public ValueTask ExecuteAsync(string artifactId, string leaseId, Func<CancellationToken, ValueTask> write,
            CancellationToken cancellationToken = default) => inner.ExecuteAsync(artifactId, leaseId, write, cancellationToken);

        public ValueTask ExecuteFencedAsync(IReadOnlyCollection<WorkflowExecutableIdentity> roots, string leaseId,
            Func<IReadOnlyList<WorkflowExecutableRootWriteLease>, CancellationToken, ValueTask> write,
            CancellationToken cancellationToken = default)
        {
            var requested = Assert.Single(roots);
            Assert.Equal(physical.ArtifactId, requested.ArtifactId);
            Assert.Equal(physical.ArtifactHash, requested.ArtifactHash);
            Assert.NotEqual(physical, requested);
            return inner.ExecuteFencedAsync([physical], leaseId, write, cancellationToken);
        }
    }

    private sealed class Accessor(PersistenceScope scope) : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current => PersistenceAccessContext.Scoped(scope);
    }

    private sealed class Codec : IRuntimeRecoveryContinuationCodec
    {
        public string Encode(string purpose, ReadOnlySpan<byte> payload) => Convert.ToBase64String(payload);
        public byte[] Decode(string purpose, string token) => Convert.FromBase64String(token);
        public string EncodeJson(string purpose, ReadOnlySpan<byte> payload) => Encode(purpose, payload);
        public byte[] DecodeJson(string purpose, string token) => Decode(purpose, token);
    }
}
