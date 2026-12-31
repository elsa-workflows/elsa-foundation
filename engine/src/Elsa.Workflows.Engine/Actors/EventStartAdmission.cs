using Elsa.Actors.Admissions;
using Elsa.Actors.Durable;
using System.Text.Json;
using Elsa.Actors.Addressing;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Durable;
using MetadataLimitExceeded = Elsa.Actors.Durable.MetadataLimitExceeded;
using StartSpec = Elsa.Actors.Durable.StartSpec;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>The rules by which events start the published workflows of one tenant.</summary>
/// <param name="wake">Receives each workflow that was started, when the store itself cannot wake its owner.</param>
internal sealed class EventStartAdmission(IDeliveryStore store, BoundScope scope, RootAdmissionPressure? pressure, Action<InstanceRef>? wake = null)
    : IEventStartAdmissions
{
    private const int PageSize = 64;

    private readonly string _tenant = scope.Tenant;

    public Task<EventRegistrationResult> ApplyAsync(string slot, long revision, IReadOnlyList<EventStartRegistration> registrations,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(revision);
        var keys = EventStartRegistration.Encode(slot, registrations).Select((item, ordinal) =>
            new EventSlotKey(ordinal, item.Registration.Node, EventAdmission.Qualify(_tenant, item.Registration.Key), item.Authority)).ToArray();
        var next = new EventSlot(revision, FoundationRootCreator.OperationDigest(JsonSerializer.Serialize(keys)));
        return store.RunAsync(async (transaction, token) =>
        {
            // The slot goes first, so that nobody replaces its keys before they are locked. A publisher locks the same keys.
            await transaction.LockEventSlotAsync(_tenant, slot, token);
            var current = await transaction.FindEventSlotAsync(_tenant, slot, token);
            if (revision < current?.Revision) return EventRegistrationResult.Stale;
            if (revision == current?.Revision) return current == next ? EventRegistrationResult.Duplicate : EventRegistrationResult.Conflict;

            var replaced = await transaction.ReadEventSlotKeysAsync(_tenant, slot, token);
            await transaction.LockEventKeysAsync([.. replaced, .. keys.Select(key => key.Key)], token);
            await transaction.ReplaceEventSlotAsync(_tenant, slot, next, keys, token);
            return EventRegistrationResult.Applied;
        }, cancellationToken);
    }

    public Task<long> ReadPendingTailAsync(CancellationToken cancellationToken) =>
        store.RunAsync((transaction, token) => transaction.ReadLastPendingEventStartAsync(_tenant, token), cancellationToken, readOnly: true);

    public Task<IReadOnlyList<EventStartScanItem>> ReadPendingPageAsync(long after, long through, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(after);
        ArgumentOutOfRangeException.ThrowIfLessThan(through, after);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, PageSize);
        return store.RunAsync<IReadOnlyList<EventStartScanItem>>(async (transaction, token) =>
            [.. (await transaction.ReadPendingEventStartsAsync(_tenant, after, through, limit, token))
                .Select(start => new EventStartScanItem(start.Ordinal, EventStartRules.Read(_tenant, start)))], cancellationToken, readOnly: true);
    }

    public async Task<Admission> AdmitAsync(string target, Func<EventStartTarget, Elsa.Actors.Core.StartSpec> start, ProtectRootStartAsync protect,
        CancellationToken cancellationToken)
    {
        if (!FoundationRootCreator.IsGeneratedReference(target)) return new(AdmissionOutcome.Refused);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(InlineStartRules.OneWayBudget);
        try
        {
            var found = await store.RunAsync((transaction, token) => transaction.FindEventStartAsync(_tenant, target, exclusive: false, token), budget.Token,
                readOnly: true) ?? throw EventStartRules.Refused();
            if (found.Settled is { } settled) return new(AdmissionOutcome.Duplicate, new ActorRef(EventStartRules.RequireBorn(settled).Reference));
            var selected = start(EventStartRules.Read(_tenant, found));
            var spec = new StartSpec(selected.Type, selected.TypeData, selected.Input, Ephemeral: selected.Ephemeral,
                History: (Elsa.Actors.Durable.History)selected.History) { ExclusiveKey = selected.ExclusiveKey };
            // The start itself remembers its workflow, so it needs no receipt of its operation.
            var admission = new ProtectedRootAdmission(store, deduplicationWindow: TimeSpan.Zero, pressure);
            return await admission.AdmitAsync(new(_tenant, target, spec, EventTarget: target), protect, budget.Token, cancellationToken, wake) ?? Unavailable();
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !cancellationToken.IsCancellationRequested) { return Unavailable(); }
        catch (RootAdmissionRefused refusal) { return refusal.Admission; }
        catch (MetadataLimitExceeded) { return new(AdmissionOutcome.Refused); }

        static Admission Unavailable() => new(AdmissionOutcome.Refused, Reason: RefusalReason.NodeBusy, RetryAfter: TimeSpan.FromSeconds(1));
    }

    public Task<bool> ConfirmDrainedAsync(string slot, long revision, CancellationToken cancellationToken) =>
        store.RunAsync(async (transaction, token) =>
            // In this order, because no event adds starts for a revision that its slot has moved past.
            (await transaction.FindEventSlotAsync(_tenant, slot, token))?.Revision > revision &&
            !await transaction.HasOpenEventStartsAsync(_tenant, slot, revision, token), cancellationToken, readOnly: true);

    // The id of a start comes from its event, and an event is delivered once. So a start that is gone cannot come back, and an attempt on it is refused.
    public Task<int> PruneSettledAsync(CancellationToken cancellationToken) =>
        store.RunAsync(async (transaction, token) =>
            await transaction.ForgetSettledEventStartsAsync(_tenant, await transaction.ReadClockAsync(token), PageSize, token), cancellationToken);
}
