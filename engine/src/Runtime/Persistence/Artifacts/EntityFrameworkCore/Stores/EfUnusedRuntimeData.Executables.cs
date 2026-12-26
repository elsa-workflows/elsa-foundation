using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using static Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores.EfRuntimeOperationalStoreSupport;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

/// <remarks>
/// Whoever starts to need an executable holds a root write lease on it, or locks its coordination row, until that is
/// stored. A deletion guard excludes both. So what the guarded check does not find cannot appear before the delete.
/// </remarks>
internal sealed partial class EfUnusedRuntimeData(RuntimeDbContext context, IPersistenceAccessContextAccessor access, TimeProvider clock,
    ILogger<EfUnusedRuntimeData> logger) : IUnusedRuntimeData
{
    // A publish saves an executable first and refers to it afterwards.
    private static readonly TimeSpan PublishTime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan GuardTime = TimeSpan.FromMinutes(1);
    // They are read for every page, so with more than this wait until they have been delivered or deleted.
    private const int MaxDeliveries = 10_000;

    private readonly EfWorkflowExecutableStore _executables = new(context, access, clock);

    public async Task<(int Deleted, string? Next)> DeleteExecutablesAsync(string? after, int limit, CancellationToken cancellationToken)
    {
        var scope = RequireScope(access);
        var query = Unused(scope);
        if (after is not null) query = query.Where(row => string.Compare(row.ArtifactIdHash, after) > 0);
        var page = await query.OrderBy(row => row.ArtifactIdHash).Take(limit).Select(row => new { row.ArtifactId, row.ArtifactIdHash })
            .ToArrayAsync(cancellationToken);
        if (page.Length == 0) return (0, null);

        var candidates = page.Select(row => Decode(row.ArtifactId)).ToHashSet(StringComparer.Ordinal);
        if (!await RemoveNamedInContentAsync(scope, candidates, cancellationToken)) return (0, null);
        var guards = new List<WorkflowExecutableDeletionGuard>();
        var deleted = 0;
        try
        {
            var operation = "cleanup:" + Guid.NewGuid().ToString("N");
            foreach (var id in candidates)
                await TryAsync(id, async () =>
                {
                    var now = clock.GetUtcNow();
                    if (await _executables.TryBeginDeletionAsync(id, operation, now + GuardTime, now, now - PublishTime, cancellationToken) is { } guard)
                        guards.Add(guard);
                }, cancellationToken);
            candidates.IntersectWith(guards.Select(guard => guard.ArtifactId));
            if (candidates.Count == 0 || !await RemoveNamedInContentAsync(scope, candidates, cancellationToken)) candidates.Clear();
            foreach (var guard in guards.Where(guard => candidates.Contains(guard.ArtifactId)).ToArray())
                await TryAsync(guard.ArtifactId, async () =>
                {
                    if (!await _executables.DeleteAsync(guard, clock.GetUtcNow(), () => TryDeleteUsersAsync(scope, guard.ArtifactId, cancellationToken),
                        cancellationToken)) return;
                    guards.Remove(guard);
                    deleted++;
                }, cancellationToken);
        }
        finally
        {
            foreach (var guard in guards)
                await TryAsync(guard.ArtifactId, () => _executables.CancelDeletionAsync(guard, CancellationToken.None).AsTask(), CancellationToken.None);
        }
        return (deleted, page.Length == limit ? page[^1].ArtifactIdHash : null);
    }

    /// <summary>One executable that cannot be deleted must not keep the others.</summary>
    private async Task TryAsync(string artifactId, Func<Task> action, CancellationToken cancellationToken)
    {
        try { await action(); }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(error, "Could not delete the unused workflow executable {ArtifactId}. The next pass will retry.", artifactId);
        }
    }

    private IQueryable<WorkflowExecutableEntity> Unused(string scope)
    {
        var scopeHash = Hash(scope);
        var now = clock.GetUtcNow();
        var (nowTicks, savedBefore) = (now.UtcTicks, (now - PublishTime).UtcTicks);
        return context.WorkflowExecutables.AsNoTracking().Where(row => row.ScopeKeyHash == scopeHash &&
            context.WorkflowExecutableCoordinations.Any(state => state.Id == row.Id && state.SavedAtUtcTicks < savedBefore) &&
            !context.WorkflowExecutableSourceReferences.Any(source => source.ScopeKeyHash == scopeHash && source.ArtifactIdHash == row.ArtifactIdHash &&
                !source.IsRetired && (source.ExpiresAtUtcTicks == null || source.ExpiresAtUtcTicks > nowTicks)) &&
            !context.WorkflowExecutableDependencies.Any(edge => edge.ScopeKeyHash == scopeHash && edge.ChildArtifactIdHash == row.ArtifactIdHash) &&
            !context.EngineExecutableProtections.Any(protection => protection.ScopeKeyHash == scopeHash &&
                protection.ArtifactIdHash == row.ArtifactIdHash && protection.ReleasedAtUtcTicks == null) &&
            !context.WorkflowActivationSlots.Any(slot => slot.ScopeKeyHash == scopeHash && slot.UnpublishedArtifactIdHash == row.ArtifactIdHash) &&
            !context.EngineExecutablePins.Any(pin => pin.ScopeKeyHash == scopeHash && pin.ArtifactIdHash == row.ArtifactIdHash) &&
            !context.EngineScheduleOccurrences.Any(occurrence => occurrence.ScopeKeyHash == scopeHash &&
                occurrence.RetiredAtUtcTicks == null && occurrence.ArtifactId == row.ArtifactId));
    }

    private async Task<bool> TryDeleteUsersAsync(string scope, string artifactId, CancellationToken cancellationToken)
    {
        var (scopeHash, artifactHash) = (Hash(scope), Hash(artifactId));
        if (!await Unused(scope).AnyAsync(row => row.ArtifactIdHash == artifactHash, cancellationToken)) return false;
        await context.WorkflowExecutableSourceReferences.Where(row => row.ScopeKeyHash == scopeHash && row.ArtifactIdHash == artifactHash)
            .ExecuteDeleteAsync(cancellationToken);
        await context.EngineExecutableProtections.Where(row => row.ScopeKeyHash == scopeHash && row.ArtifactIdHash == artifactHash)
            .ExecuteDeleteAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Removes the executables that an event registration names, or a delivery that still has to start them or that an operator can retry.
    /// False when there are too many deliveries to read.
    /// </summary>
    private async Task<bool> RemoveNamedInContentAsync(string scope, HashSet<string> candidates, CancellationToken cancellationToken)
    {
        var scopeHash = Hash(scope);
        candidates.ExceptWith(await context.EngineEventPublications.AsNoTracking()
            .Where(row => row.ScopeHash == scopeHash && row.ArtifactId != null && candidates.Contains(row.ArtifactId))
            .Select(row => row.ArtifactId!).ToArrayAsync(cancellationToken));
        var read = 0;
        foreach (var deliveries in new[] { context.RuntimePostCommitOutbox.Where(row => row.ClaimableIsEligible), Settled(RuntimePostCommitOutboxStatus.FailedFinal) })
            await foreach (var row in deliveries.AsNoTracking().Where(row => row.ScopeKeyHash == scopeHash).AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                if (++read > MaxDeliveries)
                {
                    logger.LogWarning("Deletes no unused workflow executables of scope {Scope}, because more than {Limit} trigger deliveries are open or failed.",
                        scope, MaxDeliveries);
                    return false;
                }
                candidates.ExceptWith(RuntimePostCommitOutboxRow.ReadChecked(row, scope).SubscriptionDelivery.Recipients.Select(recipient => recipient.Material.ArtifactId));
            }
        return true;
    }
}
