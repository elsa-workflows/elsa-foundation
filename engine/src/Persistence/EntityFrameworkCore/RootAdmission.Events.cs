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

    internal IEventStartAdmissions BindEventStarts(ActorCore.BoundScope scope) => new EventStartAdmission(Store, scope, pressure);

    internal IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(ActorCore.BoundScope scope) => new EventOutbox(_background, scope);
}
