using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>Workflow projections for a tenant and an exact run. A payload read commits its audit before returning.</summary>
internal interface IWorkflowReadStore
{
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
