using Elsa.Actors.Admissions;
using Elsa.Actors.Durable;
using Elsa.Actors.Core;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Durable;
using IActorType = Elsa.Actors.Core.IActorType;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>The rules of retention: how a tenant's policy changes, and which ended workflows a sweep deletes.</summary>
internal sealed class RootRetention(IDeliveryStore store, string actorType) : IActorRetentionPolicies
{
    private readonly string _type = DurableKeyJson.Write(actorType);

    public async ValueTask<ActorRetentionPolicy> ReadRetentionPolicyAsync(BoundScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return await store.RunAsync((transaction, token) => ReadPolicyAsync(transaction, scope.Tenant, hold: false, token), cancellationToken, readOnly: true);
    }

    public async ValueTask<ActorRetentionPolicyChange> TryApplyRetentionPolicyAsync(BoundScope scope, long expectedRevision, ActorRetentionWindows proposed,
        long automaticNewlyEligibleLimit, string? confirmation = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(proposed);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedRevision);
        ArgumentOutOfRangeException.ThrowIfNegative(automaticNewlyEligibleLimit);
        foreach (var (_, window) in ByStatus(proposed))
            if (window is { } finite) ArgumentOutOfRangeException.ThrowIfLessThan(finite, TimeSpan.Zero, nameof(proposed));

        var tenant = scope.Tenant;
        return await store.RunAsync<ActorRetentionPolicyChange>(async (transaction, token) =>
        {
            await transaction.LockRetentionPolicyAsync(tenant, token);
            var current = await ReadPolicyAsync(transaction, tenant, hold: false, token);
            var now = await transaction.ReadClockAsync(token);
            var quote = new ActorRetentionQuote(await CountNewlyExpiredAsync(transaction, tenant, current.Windows, proposed, now, token), now);
            if (current.Revision != expectedRevision) return new(ActorRetentionPolicyChangeOutcome.Stale, current, quote);
            if (current.Windows == proposed) return new(ActorRetentionPolicyChangeOutcome.Unchanged, current, quote);

            var key = await transaction.ReadIssuerAsync(token);
            var approval = new RetentionApproval(tenant, _type, key);
            if (quote.NewlyEligible > automaticNewlyEligibleLimit && !approval.Confirms(confirmation, current.Revision, proposed))
                return new(ActorRetentionPolicyChangeOutcome.OverLimit, current, quote, approval.Seal(current.Revision, proposed));

            var next = new ActorRetentionPolicy(checked(current.Revision + 1), proposed);
            await transaction.WriteRetentionPolicyAsync(tenant, new RetentionPolicySeal(tenant, _type, key).Close(next), token);
            return new(ActorRetentionPolicyChangeOutcome.Applied, next, quote);
        }, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// An owner works on an ended workflow only when a message waits for it, and such a workflow is kept, so a sweep needs no owner.
    /// </remarks>
    public async ValueTask<ActorRetentionPage> DeleteExpiredAsync(BoundScope scope, IActorType actor, int limit, ActorRetentionCursor? from = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var tenant = scope.Tenant;
        return await store.RunAsync<ActorRetentionPage>(async (transaction, token) =>
        {
            var policy = await ReadPolicyAsync(transaction, tenant, hold: true, token);
            var now = await transaction.ReadClockAsync(token);
            var page = await ReadExpiredAsync(transaction, tenant, policy.Windows, now, limit, from, token);
            var (free, unreadable) = await ReadUnprotectedAsync(transaction, tenant, actor, page, now, token);
            var deleted = free.Count == 0 ? 0 : await transaction.DeleteIdleAsync(tenant, free, token);
            return new(deleted, unreadable, page.Length == limit ? new(page[^1].EndedAt, page[^1].Reference) : null);
        }, cancellationToken);
    }

    /// <summary>The last time at which a workflow can have ended to be past <paramref name="window"/> at <paramref name="now"/>.</summary>
    internal static long Cutoff(TimeSpan window, long now)
    {
        // An end is stored in whole milliseconds, so a part of a millisecond counts as a whole one.
        var (whole, part) = Math.DivRem(window.Ticks, TimeSpan.TicksPerMillisecond);
        return now - whole - (part == 0 ? 0 : 1);
    }

    private static (InstanceStatus Status, TimeSpan? Window)[] ByStatus(ActorRetentionWindows windows) =>
        [(InstanceStatus.Finished, windows.Finished), (InstanceStatus.Cancelled, windows.Cancelled), (InstanceStatus.Faulted, windows.Faulted)];

    private async Task<ActorRetentionPolicy> ReadPolicyAsync(IRetentionTransaction transaction, string tenant, bool hold, CancellationToken token) =>
        new RetentionPolicySeal(tenant, _type, await transaction.ReadIssuerAsync(token))
            .Open(await transaction.FindRetentionPolicyAsync(tenant, hold, token));

    /// <summary>How many ended workflows expire under <paramref name="proposed"/> and not yet under <paramref name="current"/>.</summary>
    private async Task<long> CountNewlyExpiredAsync(IRetentionTransaction transaction, string tenant, ActorRetentionWindows current,
        ActorRetentionWindows proposed, long now, CancellationToken token)
    {
        var count = 0L;
        foreach (var ((status, window), (_, previous)) in ByStatus(proposed).Zip(ByStatus(current)))
            if (window is { } next && next != previous)
                count += await transaction.CountEndedAsync(tenant, actorType, status, previous is { } before ? Cutoff(before, now) : null, Cutoff(next, now), token);
        return count;
    }

    /// <summary>The first expired workflows after <paramref name="from"/>, oldest first.</summary>
    private static async Task<EndedRoot[]> ReadExpiredAsync(IRetentionTransaction transaction, string tenant, ActorRetentionWindows windows, long now,
        int limit, ActorRetentionCursor? from, CancellationToken token)
    {
        var expired = new List<EndedRoot>();
        foreach (var (status, window) in ByStatus(windows))
            if (window is { } finite) expired.AddRange(await transaction.ReadEndedAsync(tenant, status, Cutoff(finite, now), from, limit, token));
        return [.. expired.OrderBy(run => run.EndedAt).ThenBy(run => run.Reference, StringComparer.Ordinal).Take(limit)];
    }

    /// <summary>Which of these have nothing left to do and are not protected by their type, with the revision at which that was so.</summary>
    private async Task<(Dictionary<string, long> Free, int Unreadable)> ReadUnprotectedAsync(IRetentionTransaction transaction, string tenant,
        IActorType actor, EndedRoot[] page, long now, CancellationToken token)
    {
        var (free, unreadable) = (new Dictionary<string, long>(), 0);
        await foreach (var run in transaction.ReadIdleAsync(tenant, page.Select(run => run.Actor), token))
            switch (await IsProtectedAsync(actor, run, now, token))
            {
                case null: unreadable++; break;
                case false: free.Add(run.Actor, run.Revision); break;
            }
        return (free, unreadable);
    }

    /// <summary>Null when that cannot be read. Such a workflow is kept, and does not stop the sweep.</summary>
    private async ValueTask<bool?> IsProtectedAsync(IActorType actor, IdleRoot run, long now, CancellationToken token)
    {
        if (run.Content is not var (header, state)) return null;
        if (header.Type != actorType) return true;
        try
        {
            return actor is IActorTerminalDeletionGuard { HasExternalDeletionGuard: true } guard
                ? await guard.ProtectsTerminalDeletionAsync(header, state, now, token)
                : actor.ProtectsDeletion(header, state, now);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }
}
