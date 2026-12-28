using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>Only the creator header is needed to identify an admitted run before it has an actor row.</summary>
internal sealed record PendingRootStartHeader(string Reference, string Type, string TypeData);

internal interface IPendingRootStartReads
{
    ValueTask<IReadOnlyList<PendingRootStartHeader>> ReadPendingStartsAsync(Elsa.Actors.Core.BoundScope scope,
        string? after, int limit, CancellationToken token);
}

/// <summary>Workflow projections for a tenant. A payload read commits its audit before returning.</summary>
internal interface IWorkflowReadStore
{
    Task<IReadOnlyList<PendingRootStartHeader>> ReadPendingStartsAsync(string tenant, string? after, int limit, CancellationToken token);
    Task<Contract.ActorTerminalOutput?> ReadRootTerminalOutputAsync(string tenant, string reference, long endedAt, bool includeValues, CancellationToken token);
    Task<Contract.ActorPlaybackPage?> ReadRootPlaybackAsync(string tenant, string reference, Contract.ActorPlaybackQuery query, CancellationToken token);

    /// <summary>The values one activity execution recorded, in the order the actor wrote them.</summary>
    Task<IReadOnlyList<Contract.ActorRecordedValue>> ListRecordedValuesAsync(string tenant, string reference, string activityExecution,
        CancellationToken token);
    Task<Contract.ActorRecordedValuePayload?> ReadRecordedValueAsync(string tenant, string reference, string activityExecution, long revision,
        int ordinal, string subject, string correlation, CancellationToken token);
    Task<bool> EraseRecordedValueAsync(string tenant, string reference, string activityExecution, long revision, int ordinal, CancellationToken token);
    Task<int> ExpireRecordedValuesAsync(string tenant, CancellationToken token);
}
