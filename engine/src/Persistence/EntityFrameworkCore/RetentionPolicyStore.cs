using System.Security.Cryptography;
using System.Text;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// How long a tenant keeps its ended workflows, in the open transaction of <paramref name="db"/>. The row carries a keyed hash, so that a change
/// that did not come through here deletes nothing.
/// </summary>
internal sealed class RetentionPolicyStore(EngineDb db, EngineDbContext engine, string tenant, string actorType)
{
    private static readonly ActorRetentionPolicy KeepEverything = new(0, new());

    private readonly EngineDialect _dialect = EngineDialect.For(db);
    private readonly string _type = DurableKeyJson.Write(actorType);

    /// <summary>Refuses a window that is negative.</summary>
    internal static void Require(ActorRetentionWindows windows)
    {
        foreach (var (_, window) in ByStatus(windows))
            if (window is { } finite) ArgumentOutOfRangeException.ThrowIfLessThan(finite, TimeSpan.Zero, nameof(windows));
    }

    /// <summary>The window of each status in which a workflow can end.</summary>
    internal static (InstanceStatus Status, TimeSpan? Window)[] ByStatus(ActorRetentionWindows windows) =>
        [(InstanceStatus.Finished, windows.Finished), (InstanceStatus.Cancelled, windows.Cancelled), (InstanceStatus.Faulted, windows.Faulted)];

    /// <summary>The last time at which a workflow can have ended to be past <paramref name="window"/> at <paramref name="now"/>.</summary>
    internal static long Cutoff(TimeSpan window, long now)
    {
        // An end is stored in whole milliseconds, so a part of a millisecond counts as a whole one.
        var (whole, part) = Math.DivRem(window.Ticks, TimeSpan.TicksPerMillisecond);
        return now - whole - (part == 0 ? 0 : 1);
    }

    /// <summary>The policy that a sweep deletes by. It stays as it is until the transaction ends.</summary>
    internal async Task<ActorRetentionPolicy> HoldAsync(CancellationToken token) =>
        Decode(await _dialect.HoldShared<RetentionPolicyEntity>(engine, "\"Tenant\" = {0}", tenant).AsNoTracking().SingleOrDefaultAsync(token),
            await ReadIssuerKeyAsync(token));

    internal async Task<(ActorRetentionPolicy Policy, RetentionPolicyEntity? Row, byte[] IssuerKey)> ReadAsync(CancellationToken token)
    {
        var row = await engine.Set<RetentionPolicyEntity>().SingleOrDefaultAsync(row => row.Tenant == tenant, token);
        var key = await ReadIssuerKeyAsync(token);
        return (Decode(row, key), row, key);
    }

    /// <summary>
    /// Changes the policy at <paramref name="expectedRevision"/>. When that makes more workflows expire than <paramref name="automaticLimit"/>, it
    /// needs the <paramref name="confirmation"/> that the refusal hands out.
    /// </summary>
    [CrossesPartitions(CrossPartitionWork.RetentionPolicy)]
    internal async Task<ActorRetentionPolicyChange> TryApplyAsync(long expectedRevision, ActorRetentionWindows proposed, long automaticLimit,
        string? confirmation, CancellationToken token)
    {
        // Two first changes of a tenant find no row to wait for.
        await _dialect.LockKeysAsync(db, ["retention-policy:" + tenant], token);
        var (current, row, key) = await ReadAsync(token);
        var now = await _dialect.ReadTimeAsync(db, token);
        var quote = new ActorRetentionQuote(current.Windows == proposed ? 0 : await CountNewlyExpiredAsync(current.Windows, proposed, now, token), now);
        if (current.Revision != expectedRevision) return new(ActorRetentionPolicyChangeOutcome.Stale, current, quote);
        if (current.Windows == proposed) return new(ActorRetentionPolicyChangeOutcome.Unchanged, current, quote);
        var approval = new RetentionApproval(tenant, _type, key);
        if (quote.NewlyEligible > automaticLimit && !approval.Confirms(confirmation, current.Revision, proposed))
            return new(ActorRetentionPolicyChangeOutcome.OverLimit, current, quote, approval.Seal(current.Revision, proposed));

        row ??= engine.Add(new RetentionPolicyEntity { Tenant = tenant, ActorType = _type }).Entity;
        row.Revision = checked(current.Revision + 1);
        (row.FinishedTicks, row.CancelledTicks, row.FaultedTicks) = (proposed.Finished?.Ticks, proposed.Cancelled?.Ticks, proposed.Faulted?.Ticks);
        row.Authentication = Authenticate(row, key);
        await engine.SaveChangesAsync(token);
        return new(ActorRetentionPolicyChangeOutcome.Applied, new(row.Revision, proposed), quote);
    }

    /// <summary>How many ended workflows expire under <paramref name="proposed"/> and not yet under <paramref name="current"/>.</summary>
    private async Task<long> CountNewlyExpiredAsync(ActorRetentionWindows current, ActorRetentionWindows proposed, long now, CancellationToken token)
    {
        var (count, type) = (0L, _dialect.ToDocument(_type));
        foreach (var ((status, window), (_, previous)) in ByStatus(proposed).Zip(ByStatus(current)))
        {
            if (window is null) continue;
            var expired = Expired(engine, tenant, status, Cutoff(window.Value, now)).Where(run => run.Type == type);
            if (previous is not null)
            {
                var before = Cutoff(previous.Value, now);
                expired = expired.Where(run => run.SortAt > before);
            }
            count += await expired.LongCountAsync(token);
        }
        return count;
    }

    /// <summary>The tenant's workflows that ended with <paramref name="status"/> until <paramref name="cutoff"/>. The list sorts them by their end.</summary>
    internal static IQueryable<ActorListItemEntity> Expired(EngineDbContext engine, string tenant, InstanceStatus status, long cutoff) =>
        engine.Set<ActorListItemEntity>().Where(run => run.Tenant == tenant && run.Status == (int)status && run.SortAt <= cutoff &&
            run.EndedAt != null && run.ParkAt == null);

    private async Task<byte[]> ReadIssuerKeyAsync(CancellationToken token) =>
        await engine.Set<ReferenceIssuerEntity>().Select(issuer => issuer.Key).SingleOrDefaultAsync(token) ??
        throw new StoreFormatException("The store has no key to issue references with.");

    private ActorRetentionPolicy Decode(RetentionPolicyEntity? row, byte[] key)
    {
        if (row is null) return KeepEverything;
        if (row.ActorType != _type || !CryptographicOperations.FixedTimeEquals(row.Authentication, Authenticate(row, key)))
            throw new StoreFormatException("The tenant retention policy is invalid or unauthenticated.");
        return new(row.Revision, new(Window(row.FinishedTicks), Window(row.CancelledTicks), Window(row.FaultedTicks)));

        static TimeSpan? Window(long? ticks) => ticks is { } finite ? TimeSpan.FromTicks(finite) : null;
    }

    private static byte[] Authenticate(RetentionPolicyEntity row, byte[] key) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(DurableKeyJson.Write(new
    {
        Domain = "elsa-preview/retention-policy/1", row.Tenant, Type = row.ActorType, row.Revision, row.FinishedTicks, row.CancelledTicks, row.FaultedTicks
    })));
}
