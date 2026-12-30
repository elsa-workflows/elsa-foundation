using Elsa.Actors.Durable;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>The events that workflows of one tenant published, for the host to hand on. Each stays until the host confirms that it did.</summary>
internal sealed class EventOutbox(IDeliveryStore store, BoundScope scope) : IAuthoredStandaloneEventOutbox
{
    private const int PageSize = 32;

    public async ValueTask<IReadOnlyList<AuthoredStandaloneEvent>> ReadAsync(AuthoredStandaloneEventCursor? after = null,
        CancellationToken cancellationToken = default)
    {
        if (after is not null && (after.CommittedAt <= 0 || !FoundationRootCreator.IsGeneratedReference(after.Occurrence)))
            throw new ArgumentException("The standalone Event cursor is invalid.", nameof(after));
        var page = await RunAsync((transaction, token) => transaction.ReadOutgoingEventsAsync(after, PageSize, token), readOnly: true, cancellationToken);
        return [.. page.Select(outgoing => outgoing.Read(scope.Tenant))];
    }

    public async ValueTask<bool> AcknowledgeAsync(string occurrence, string transferFingerprint, CancellationToken cancellationToken = default)
    {
        if (!FoundationRootCreator.IsGeneratedReference(occurrence) || !FoundationRootCreator.IsGeneratedReference(transferFingerprint))
            throw new ArgumentException("The standalone Event acknowledgement is invalid.");
        return await RunAsync((transaction, token) => transaction.TryRemoveOutgoingEventAsync(occurrence, transferFingerprint, token), readOnly: false,
            cancellationToken);
    }

    private Task<T> RunAsync<T>(Func<IEventOutboxTransaction, CancellationToken, Task<T>> work, bool readOnly, CancellationToken cancellationToken) =>
        store.RunAsync(async (transaction, token) =>
            !scope.IsHostIsolated && await transaction.ReadOutboxTenantAsync(token) == scope.Tenant ? await work(transaction, token)
                : throw new NotSupportedException("This actor scope cannot transfer authored standalone Events."), cancellationToken, readOnly);
}
