using Elsa.Workflows.Engine.Actors;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class RootAdmission
{
    private EventAdmission Events => new(Store, deduplicationWindow, pressure);

    /// <summary>The events that are kept for workflows that begin to wait. Each host looks after them in the background.</summary>
    internal KeptEvents KeptEvents => new(_background);

    /// <summary>Publishes an event for the caller <paramref name="request"/>, who waits for the answer of the workflow that gets it.</summary>
    /// <param name="reserved">An attempt that the caller of this method already began.</param>
    internal Task<HeldRootAdmission> PublishRequestAsync(HeldRootRequest request, string key, string? payload, CancellationToken token,
        RootAdmissionPressure.Attempt? reserved = null) => Events.PublishAsync(request, key, payload, token, reserved);

    internal Task<ActorCore.Admission> PublishPublicEventAsync(string tenant, string key, string id, string? payload, ActorCore.AddOptions? options,
        CancellationToken token) => Events.PublishAsync(tenant, key, id, payload, options, token);

    /// <inheritdoc cref="EventAdmission.DeliverPreparedWaitsAsync"/>
    internal Task<PreparedWaitReceipt> DeliverPreparedWaitsAsync(ActorCore.BoundScope scope, string operation, string sourceDigest,
        IReadOnlyList<PreparedWaitDelivery> deliveries, bool allowNew, CancellationToken token, RootAdmissionPressure.Attempt? reserved = null) =>
        Events.DeliverPreparedWaitsAsync(scope, operation, sourceDigest, deliveries, allowNew, token, reserved);

    /// <summary>The events that workflows of <paramref name="scope"/> published for the host to pass on.</summary>
    internal IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(ActorCore.BoundScope scope) => new BoundAuthoredStandaloneEventOutbox(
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
        ProtectRootStartAsync protect, CancellationToken caller) => new ProtectedRootAdmission(Store, deduplicationWindow, pressure)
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
