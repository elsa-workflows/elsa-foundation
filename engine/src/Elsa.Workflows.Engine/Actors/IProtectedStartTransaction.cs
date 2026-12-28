using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>One open transaction on starts that a host protects before they are admitted.</summary>
internal interface IProtectedStartTransaction : IRootStartTransaction
{
    /// <summary>
    /// The root that the Event target already started, or null when it still waits. Refuses a target that is unknown or asks for
    /// another start. With <paramref name="settling"/> it also keeps others from settling the target until the transaction ends.
    /// </summary>
    Task<string?> FindEventStartedAsync(string tenant, string target, StartSpec start, bool settling, CancellationToken token);

    /// <summary>Records that the prepared root settled the Event target.</summary>
    Task SettleEventAsync(string tenant, string target, StartSpec start, PreparedRootStart prepared, CancellationToken token);

    /// <summary>Removes the Event target, so that it never starts a root.</summary>
    Task DropEventAsync(string tenant, string target, CancellationToken token);

    /// <summary>Records a preparation, so that cleanup keeps the executable it selects.</summary>
    Task RecordPreparationAsync(PreparedRootStart prepared, string? executable, CancellationToken token);

    /// <summary>Removes the exact preparation. False when it no longer exists.</summary>
    Task<bool> TryRemovePreparationAsync(PreparedRootStart prepared, CancellationToken token);

    /// <summary>Whether the exact prepared root was born. A birth stays after its workflow retired.</summary>
    Task<bool> IsBornAsync(PreparedRootStart prepared, CancellationToken token);

    /// <summary>Whether the exact prepared root retired, can never start, or neither.</summary>
    Task<RootStartProof> ReadProofAsync(PreparedRootStart prepared, CancellationToken token);

    /// <summary>Whether a root that has not retired, or a preparation, selects the executable.</summary>
    Task<bool> HasLiveExecutableAsync(string tenant, string executable, CancellationToken token);

    /// <summary>The first response the exact root committed under the key, or null.</summary>
    Task<PreparedRootResponse?> ReadResponseAsync(PreparedRootStart prepared, string key, CancellationToken token);

    /// <summary>Removes a bounded number of the tenant's preparations whose deadline is at or before <paramref name="now"/>.</summary>
    Task<int> RemoveExpiredPreparationsAsync(string tenant, long now, CancellationToken token);
}
