using Elsa.Weaver.Core.Audit;

namespace Elsa.Weaver.Audit;

/// <summary>
/// Process-local audit records and their session ownership association. One monitor orders append,
/// association and query, so an owner query observes a consistent snapshot of both.
/// </summary>
internal sealed class InMemoryWeaverAuditStore : IWeaverAuditSink, IWeaverAuditReader, IWeaverAuditOwnership
{
    private readonly List<WeaverAuditEvent> _events = [];
    private readonly Dictionary<string, (string ActorId, string TenantId)> _owners = new(StringComparer.Ordinal);

    public Task EmitAsync(WeaverAuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        lock (_events)
            _events.Add(auditEvent);

        return Task.CompletedTask;
    }

    public Task<IReadOnlyCollection<WeaverAuditEvent>> ListAsync(string? sessionId = null, int? take = null, CancellationToken cancellationToken = default)
    {
        lock (_events)
        {
            IEnumerable<WeaverAuditEvent> query = _events
                .Where(x => sessionId is null || string.Equals(x.SessionId, sessionId, StringComparison.Ordinal))
                .OrderByDescending(x => x.CreatedAt);

            if (take is > 0)
                query = query.Take(take.Value);

            return Task.FromResult<IReadOnlyCollection<WeaverAuditEvent>>(query.ToList());
        }
    }

    public Task<WeaverAuditQueryResult> ListOwnedAsync(WeaverAuditOwnerQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(query.ActorId, nameof(query));
        ArgumentException.ThrowIfNullOrWhiteSpace(query.TenantId, nameof(query));
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Take, 1, nameof(query));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Take, WeaverAuditOwnerQuery.MaxTake, nameof(query));
        cancellationToken.ThrowIfCancellationRequested();
        lock (_events)
        {
            // Ownership and the session filter apply before ordering and the limit; ties keep the latest append first.
            var events = _events
                .Select((item, sequence) => (Item: item, Sequence: sequence))
                .Where(x => x.Item.SessionId is { } sessionId
                    && (query.SessionId is null || string.Equals(sessionId, query.SessionId, StringComparison.Ordinal))
                    && _owners.TryGetValue(sessionId, out var owner)
                    && string.Equals(owner.ActorId, query.ActorId, StringComparison.Ordinal)
                    && string.Equals(owner.TenantId, query.TenantId, StringComparison.Ordinal))
                .OrderByDescending(x => x.Item.CreatedAt)
                .ThenByDescending(x => x.Sequence)
                .Take(query.Take)
                .Select(x => x.Item)
                .ToList();
            return Task.FromResult(new WeaverAuditQueryResult(WeaverAuditQueryOutcome.Succeeded, events.AsReadOnly()));
        }
    }

    public Task<bool> AssociateAsync(string sessionId, string actorId, string tenantId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actorId);
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_events)
        {
            if (_owners.TryGetValue(sessionId, out var owner))
                return Task.FromResult(string.Equals(owner.ActorId, actorId, StringComparison.Ordinal)
                    && string.Equals(owner.TenantId, tenantId, StringComparison.Ordinal));
            _owners[sessionId] = (actorId, tenantId);
            return Task.FromResult(true);
        }
    }
}
