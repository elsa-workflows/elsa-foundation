using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>A tenant's retention policy as stored. A window counts ticks, and null keeps the workflows that ended that way.</summary>
/// <param name="Authentication">What <see cref="RetentionPolicySeal"/> recognizes its own rows by.</param>
internal sealed record StoredRetentionPolicy(string ActorType, long Revision, long? FinishedTicks, long? CancelledTicks, long? FaultedTicks,
    byte[] Authentication);

/// <summary>A workflow that ended.</summary>
/// <param name="Actor">The id under which its owner knows it.</param>
internal sealed record EndedRoot(string Reference, long EndedAt, string Actor);

/// <summary>An ended workflow that nobody has work with, as it was at <paramref name="Revision"/>.</summary>
/// <param name="Content">Null when the store cannot read what it kept.</param>
internal sealed record IdleRoot(string Actor, long Revision, (ActorHeader Header, string State)? Content);

/// <summary>One open transaction on how long a tenant keeps its ended workflows.</summary>
internal interface IRetentionTransaction : IStoreHeadTransaction
{
    /// <summary>Makes other changes of the tenant's policy wait until this transaction ends, also when the tenant has no policy yet.</summary>
    Task LockRetentionPolicyAsync(string tenant, CancellationToken token);

    /// <summary>The tenant's policy, or null.</summary>
    /// <param name="hold">Whether the policy stays as it is until the transaction ends.</param>
    Task<StoredRetentionPolicy?> FindRetentionPolicyAsync(string tenant, bool hold, CancellationToken token);

    /// <summary>Makes <paramref name="next"/> the policy of the locked tenant.</summary>
    Task WriteRetentionPolicyAsync(string tenant, StoredRetentionPolicy next, CancellationToken token);

    /// <summary>
    /// How many of the tenant's workflows of this type ended with <paramref name="status"/> after <paramref name="after"/>, if given, and not
    /// later than <paramref name="until"/>. A parked workflow has not ended.
    /// </summary>
    Task<long> CountEndedAsync(string tenant, string actorType, InstanceStatus status, long? after, long until, CancellationToken token);

    /// <summary>
    /// The first <paramref name="limit"/> of the tenant's workflows that ended with <paramref name="status"/> not later than
    /// <paramref name="until"/>, by their end and then their reference, after <paramref name="from"/>. A parked workflow has not ended.
    /// </summary>
    Task<IReadOnlyList<EndedRoot>> ReadEndedAsync(string tenant, InstanceStatus status, long until, ActorRetentionCursor? from, int limit,
        CancellationToken token);

    /// <summary>
    /// Those of <paramref name="actors"/> that no owner, parent or sender still has work with. A state can be large, so they come one at a time.
    /// </summary>
    IAsyncEnumerable<IdleRoot> ReadIdleAsync(string tenant, IEnumerable<string> actors, CancellationToken token);

    /// <summary>
    /// Deletes those of <paramref name="seen"/> that are still idle at the revision at which <see cref="ReadIdleAsync"/> found them, and returns
    /// how many. It leaves out a workflow that another transaction holds. A deleted workflow is still known by its reference.
    /// </summary>
    /// <param name="tenant">Whose workflows these are.</param>
    /// <param name="seen">The revision by <see cref="IdleRoot.Actor"/>. Not empty.</param>
    /// <param name="token">Stops the deletion.</param>
    Task<int> DeleteIdleAsync(string tenant, IReadOnlyDictionary<string, long> seen, CancellationToken token);
}
