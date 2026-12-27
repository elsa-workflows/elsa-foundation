using Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Contracts;

/// <summary>Retention windows for terminal actors. A null window keeps that status indefinitely.</summary>
public sealed record ActorRetentionWindows(TimeSpan? Finished = null, TimeSpan? Cancelled = null, TimeSpan? Faulted = null);

/// <summary>The number of newly eligible actors and the Unix-millisecond clock used to evaluate their ages.</summary>
public sealed record ActorRetentionQuote(long NewlyEligible, long AsOf);

/// <summary>The effective tenant default and its durable revision. Revision zero keeps all statuses indefinitely.</summary>
public sealed record ActorRetentionPolicy(long Revision, ActorRetentionWindows Windows);

/// <summary>The outcome of comparing an expected tenant policy with the current durable policy.</summary>
public enum ActorRetentionPolicyChangeOutcome
{
    Applied,
    Unchanged,
    Stale,
    OverLimit
}

/// <summary>The effective policy after the attempt and the provider's newly eligible count.</summary>
public sealed record ActorRetentionPolicyChange(ActorRetentionPolicyChangeOutcome Outcome, ActorRetentionPolicy Current,
    ActorRetentionQuote Quote, string? Confirmation = null);

/// <summary>Where a retention sweep goes on: after this ended actor.</summary>
public sealed record ActorRetentionCursor(long EndedAt, string Reference);

/// <summary>One page of a retention sweep.</summary>
/// <param name="Unreadable">Expired actors that were kept because their actor type could not say whether to protect them.</param>
/// <param name="Next">Null after the last page.</param>
public sealed record ActorRetentionPage(int Deleted, int Unreadable, ActorRetentionCursor? Next);

/// <summary>Trusted host access to the tenant default for this Foundation's configured actor type.</summary>
public interface IActorRetentionPolicies
{
    ValueTask<ActorRetentionPolicy> ReadRetentionPolicyAsync(BoundScope scope, CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes the policy only at the expected revision, and if the freshly counted increase is within the automatic limit or
    /// <paramref name="confirmation"/> confirms these windows. An unchanged policy returns a zero count. An unconfirmed increase
    /// over the limit returns the receipt that confirms this change of this store's policy at its current revision.
    /// </summary>
    ValueTask<ActorRetentionPolicyChange> TryApplyRetentionPolicyAsync(BoundScope scope, long expectedRevision,
        ActorRetentionWindows proposed, long automaticNewlyEligibleLimit, string? confirmation = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Looks at up to <paramref name="limit"/> ended actors whose window has passed, oldest first, and deletes those that have
    /// nothing left to do and that <paramref name="actor"/> does not protect. Hosts may sweep at the same time.
    /// </summary>
    ValueTask<ActorRetentionPage> DeleteExpiredAsync(BoundScope scope, IActorType actor, int limit, ActorRetentionCursor? from = null,
        CancellationToken cancellationToken = default);
}
