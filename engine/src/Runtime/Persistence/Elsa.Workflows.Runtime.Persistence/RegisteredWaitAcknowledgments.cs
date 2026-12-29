namespace Elsa.Workflows.Runtime.Persistence;

internal sealed record RegisteredWaitAcknowledgmentMarker(string Id, string RunReference);

internal interface IRegisteredWaitAcknowledgments
{
    Task AcknowledgeAsync(string tenant, string runId, string waitId, string eventId, CancellationToken token);

    Task<IReadOnlySet<string>> FindAcknowledgedAsync(string tenant, string runId,
        IReadOnlyDictionary<string, string> receipts, CancellationToken token);
    Task<IReadOnlyList<RegisteredWaitAcknowledgmentMarker>> ReadPageAsync(string tenant, string after, int count,
        CancellationToken token);

    Task RemoveRetiredMarkersAsync(string tenant, string runId, IReadOnlyList<string> ids, CancellationToken token);
}
