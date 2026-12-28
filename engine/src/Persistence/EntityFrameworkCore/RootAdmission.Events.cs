using Elsa.Workflows.Engine.Actors;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class RootAdmission
{
    /// <summary>Publishes an event for the caller <paramref name="request"/>, who waits for the answer of the workflow that gets it.</summary>
    /// <param name="reserved">An attempt that the caller of this method already began.</param>
    internal async Task<HeldRootAdmission> PublishRequestAsync(HeldRootRequest request, string key, string? payload, CancellationToken token,
        RootAdmissionPressure.Attempt? reserved = null)
    {
        if (!RootEventAdmission.IsValidPublicRequest(request, key, payload)) return HeldRootAdmission.Refused;
        using var begun = reserved is null ? pressure?.Begin(request.Tenant, RootAdmissionKind.Input) : null;
        var attempt = reserved ?? begun;
        try
        {
            var admission = await PublishAsync([request.Tenant + "_" + key], attempt, (store, now, ct) =>
                RootEventAdmission.PublishHeldPublicAsync(store.Db, request, key, payload, now, deduplicationWindow, attempt, ct), token);
            if (admission == HeldRootAdmission.Accepted) attempt?.Committed();
            return admission;
        }
        catch (RootEventAdmission.HeldPublicEventExpired) { return HeldRootAdmission.Expired; }
    }

    internal async Task<ActorCore.Admission> PublishPublicEventAsync(string tenant, string key, string id, string? payload,
        ActorCore.AddOptions? options, CancellationToken token)
    {
        if (RootPublicEventPublications.Validate(key, id, payload, options) is { } refusal) return refusal;
        using var attempt = pressure?.Begin(tenant, RootAdmissionKind.Input);
        var admission = await PublishAsync([tenant + "_" + key], attempt, (store, now, ct) => RootEventAdmission.PublishOutsideAsync(store.Db, tenant,
            key, id, payload, now, options?.KeepFor ?? TimeSpan.Zero, deduplicationWindow, attempt, ct), token);
        if (admission.Outcome == ActorCore.AdmissionOutcome.Accepted) attempt?.Committed();
        return admission;
    }

    /// <summary>Delivers events to the waits that an external source prepared for them.</summary>
    /// <param name="reserved">An attempt that the caller of this method already began.</param>
    internal async Task<PreparedWaitReceipt> DeliverPreparedWaitsAsync(Contract.BoundScope scope, string operation, string sourceDigest,
        IReadOnlyList<PreparedWaitDelivery> deliveries, bool allowNew, CancellationToken token, RootAdmissionPressure.Attempt? reserved = null)
    {
        if (scope.IsHostIsolated) throw new ArgumentException("A prepared external wait source requires an ordinary tenant.", nameof(scope));
        var selected = RootEventAdmission.SnapshotPreparedWaitDeliveries(operation, sourceDigest, deliveries);
        using var begun = reserved is null ? pressure?.Begin(scope.Tenant, RootAdmissionKind.Input) : null;
        var attempt = reserved ?? begun;
        var receipt = await PublishAsync(
            [scope.Tenant + "\u001fprepared-waits:" + operation, .. selected.Select(delivery => scope.Tenant + "_" + delivery.Key)], attempt,
            (store, now, ct) => RootEventAdmission.DeliverPreparedWaitsAsync(store.Db, scope.Tenant, operation, sourceDigest, selected, allowNew,
                now, deduplicationWindow, attempt, ct), token);
        attempt?.Committed();
        return receipt;
    }

    /// <summary>
    /// Runs <paramref name="publish"/> while no other transaction publishes for <paramref name="keys"/> or starts to wait for them.
    /// </summary>
    [CrossesPartitions(CrossPartitionWork.EventPublication)]
    private Task<T> PublishAsync<T>(string[] keys, RootAdmissionPressure.Attempt? attempt, Func<StoreTransaction, long, CancellationToken, Task<T>> publish,
        CancellationToken token) => Store.RunAsync(async (store, ct) =>
        {
            attempt?.RolledBack(); // The store may run this again.
            await store.Dialect.LockKeysAsync(store.Db, keys, ct);
            return await publish(store, await store.Dialect.ReadTimeAsync(store.Db, ct), ct);
        }, token, readOnly: attempt?.IsBusy == true);

    /// <summary>Does one step of the work that published events need in the background. False when there was nothing to do.</summary>
    [CrossesPartitions(CrossPartitionWork.EventPublication)]
    internal async Task<bool> MaintainPublicEventsAsync(RootPublicEventMaintenance.Work work, CancellationToken token)
    {
        if (work == RootPublicEventMaintenance.Work.Cleanup)
        {
            var expired = await _background.RunAsync((store, ct) => RootPublicEventPublications.FindCleanupAsync(store.Db, store.Now, ct), token, readOnly: true);
            return expired.Count > 0 && await _background.RunAsync(async (store, ct) =>
            {
                await store.Dialect.LockKeysAsync(store.Db, [.. expired.Select(publication => publication.Key)], ct);
                return await RootPublicEventPublications.CleanupAsync(store.Db, expired, await store.Dialect.ReadTimeAsync(store.Db, ct), ct);
            }, token);
        }

        var wait = await _background.RunAsync((store, ct) => RootPublicEventLiveWaits.FindAsync(store.Db, ct), token, readOnly: true);
        return wait is not null && await _background.RunAsync(async (store, ct) =>
        {
            await store.Dialect.LockKeysAsync(store.Db, [wait.Key!], ct);
            return await RootPublicEventLiveWaits.CatchUpAsync(store.Db, wait, ct);
        }, token);
    }

    /// <summary>The events that workflows of <paramref name="scope"/> published for the host to pass on.</summary>
    internal IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(Contract.BoundScope scope) => new BoundAuthoredStandaloneEventOutbox(
        (after, token) => _background.RunAsync((store, ct) => RootAuthoredStandaloneEvents.ReadAsync(store.Db, scope, after, ct), token, readOnly: true),
        (occurrence, fingerprint, token) => _background.RunAsync((store, ct) =>
            RootAuthoredStandaloneEvents.AcknowledgeAsync(store.Db, scope, occurrence, fingerprint, ct), token));

    internal Task<EventRegistrationResult> ApplyEventStartsAsync(string tenant, string slot, long revision,
        IReadOnlyList<EventStartRegistration> registrations, CancellationToken token) =>
        Store.RunAsync((store, ct) => RootEventStarts.ApplyAsync(store, tenant, slot, revision, registrations, ct), token);

    internal Task<IReadOnlyList<EventStartTarget>> ListEventStartsAsync(string tenant, string? after, CancellationToken token) =>
        Store.RunAsync((store, ct) => RootEventStarts.ListAsync(store, tenant, after, ct), token, readOnly: true);

    internal Task<long> ReadEventStartTailAsync(string tenant, CancellationToken token) =>
        Store.RunAsync((store, ct) => RootEventStarts.ReadPendingTailAsync(store, tenant, ct), token, readOnly: true);

    internal Task<IReadOnlyList<EventStartScanItem>> ReadEventStartPageAsync(string tenant, long after, long through, int limit, CancellationToken token) =>
        Store.RunAsync((store, ct) => RootEventStarts.ReadPendingPageAsync(store, tenant, after, through, limit, ct), token, readOnly: true);

    internal Task<(EventStartTarget? Pending, string? Settled)> ReadEventStartAsync(string tenant, string target, CancellationToken token) =>
        Store.RunAsync((store, ct) => RootEventStarts.ReadWorkAsync(store, tenant, target, ct), token, readOnly: true);

    internal Task<ActorCore.Admission> AdmitEventStartAsync(string tenant, string target, Func<EventStartTarget, ActorCore.StartSpec> start,
        ProtectRootStartAsync protect, CancellationToken caller) => new ProtectedRootAdmission(ProtectedStarts, deduplicationWindow, pressure)
        .AdmitEventAsync(tenant, target, start, token => ReadEventStartAsync(tenant, target, token), protect, caller);

    internal Task<bool> ConfirmEventStartRegistrationDrainedAsync(string tenant, string slot, long revision, CancellationToken token) =>
        Store.RunAsync((store, ct) => RootEventStarts.ConfirmDrainedAsync(store, tenant, slot, revision, ct), token, readOnly: true);

    internal Task<int> PruneSettledEventStartsAsync(string tenant, CancellationToken token) =>
        Store.RunAsync((store, ct) => RootEventStarts.PruneSettledAsync(store, tenant, ct), token);
}

internal sealed class BoundAuthoredStandaloneEventOutbox(
    Func<AuthoredStandaloneEventCursor?, CancellationToken, Task<IReadOnlyList<AuthoredStandaloneEvent>>> read,
    Func<string, string, CancellationToken, Task<bool>> acknowledge) : IAuthoredStandaloneEventOutbox
{
    public ValueTask<IReadOnlyList<AuthoredStandaloneEvent>> ReadAsync(AuthoredStandaloneEventCursor? after = null,
        CancellationToken cancellationToken = default) => new(read(after, cancellationToken));

    public ValueTask<bool> AcknowledgeAsync(string occurrence, string transferFingerprint, CancellationToken cancellationToken = default) =>
        new(acknowledge(occurrence, transferFingerprint, cancellationToken));
}
