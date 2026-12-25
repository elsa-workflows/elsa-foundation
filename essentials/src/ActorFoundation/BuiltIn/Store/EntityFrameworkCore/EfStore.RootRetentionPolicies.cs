using System.Security.Cryptography;
using System.Text;
using Kernel.Durable;
using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private static readonly ActorRetentionPolicy DefaultRetentionPolicy = new(0, new());

    internal sealed record RetentionPolicyRow(string ActorType, long Revision, long? FinishedTicks, long? CancelledTicks,
        long? FaultedTicks, byte[] Authentication);

    internal async Task<ActorRetentionPolicy> ReadRootRetentionPolicyAsync(BoundScope scope, string actorType, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var type = EncodeRetentionActorType(actorType);
        await using var db = create();
        RequireRetentionPolicies(db);
        return await RetentionStatements.For(db).ReadPolicyAsync(db, scope.Tenant, type, token);
    }

    internal async Task<ActorRetentionPolicyChange> TryApplyRootRetentionPolicyAsync(BoundScope scope, string actorType,
        long expectedRevision, ActorRetentionWindows proposed, long automaticNewlyEligibleLimit, string? confirmation, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(proposed);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedRevision);
        ArgumentOutOfRangeException.ThrowIfNegative(automaticNewlyEligibleLimit);
        var after = RetentionMillis.From(proposed);
        var type = EncodeRetentionActorType(actorType);
        var tenant = scope.Tenant;
        await using var db = create();
        RequireRetentionPolicies(db);
        return await RetentionStatements.For(db).ApplyPolicyAsync(db, tenant, type, expectedRevision, proposed, after,
            automaticNewlyEligibleLimit, confirmation, token);
    }

    private void RequireRetentionPolicies(KernelDb db)
    {
        if (Engine is not null || !db.Database.IsSqlite() && !postgres)
            throw new NotSupportedException("Durable retention policies require a qualified PostgreSQL or SQLite root store.");
    }

    private static string EncodeRetentionActorType(string actorType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorType);
        if (!FoundationMetadataLimits.FitsName(actorType))
            throw new ArgumentException("Invalid root retention actor type.", nameof(actorType));
        return DurableKeyJson.Write(actorType);
    }

    internal static async Task<ActorRetentionPolicyChange> EvaluatePolicyChangeAsync(ActorRetentionPolicy current, long expected,
        ActorRetentionWindows proposed, long automaticLimit, long at, RetentionApproval approval, string? confirmation, Func<RetentionMillis, Task<ActorRetentionQuote>> quote)
    {
        var impact = current.Windows == proposed
            ? new ActorRetentionQuote(0, at)
            : await quote(RetentionMillis.From(current.Windows));
        if (current.Revision != expected) return new(ActorRetentionPolicyChangeOutcome.Stale, current, impact);
        if (current.Windows == proposed) return new(ActorRetentionPolicyChangeOutcome.Unchanged, current, impact);
        if (impact.NewlyEligible > automaticLimit && !approval.Confirms(confirmation, current.Revision, proposed))
            return new(ActorRetentionPolicyChangeOutcome.OverLimit, current, impact, approval.Seal(current.Revision, proposed));
        return new(ActorRetentionPolicyChangeOutcome.Applied, new(checked(expected + 1), proposed), impact);
    }

    internal static RetentionPolicyRow EncodeRetentionPolicy(string tenant, string type, ActorRetentionPolicy policy, byte[] key)
    {
        var finished = policy.Windows.Finished?.Ticks;
        var cancelled = policy.Windows.Cancelled?.Ticks;
        var faulted = policy.Windows.Faulted?.Ticks;
        return new(type, policy.Revision, finished, cancelled, faulted,
            AuthenticateRetentionPolicy(tenant, type, policy.Revision, finished, cancelled, faulted, key));
    }

    internal static ActorRetentionPolicy DecodeRetentionPolicy(string tenant, string type, RetentionPolicyRow? row, byte[] key)
    {
        if (row is null) return DefaultRetentionPolicy;
        if (!string.Equals(row.ActorType, type, StringComparison.Ordinal) || row.Revision <= 0 ||
            row.FinishedTicks is < 0 || row.CancelledTicks is < 0 || row.FaultedTicks is < 0 ||
            !CryptographicOperations.FixedTimeEquals(row.Authentication,
                AuthenticateRetentionPolicy(tenant, type, row.Revision, row.FinishedTicks, row.CancelledTicks, row.FaultedTicks, key)))
            throw new StoreFormatException("The tenant retention policy is invalid or unauthenticated.");
        return new(row.Revision, new(ToWindow(row.FinishedTicks), ToWindow(row.CancelledTicks), ToWindow(row.FaultedTicks)));
    }

    private static TimeSpan? ToWindow(long? ticks) => ticks is { } finite ? TimeSpan.FromTicks(finite) : null;

    private static byte[] AuthenticateRetentionPolicy(string tenant, string type, long revision, long? finishedTicks,
        long? cancelledTicks, long? faultedTicks, byte[] key) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(DurableKeyJson.Write(new
        {
            Domain = "elsa-preview/retention-policy/1", Tenant = tenant, Type = type, Revision = revision,
            FinishedTicks = finishedTicks, CancelledTicks = cancelledTicks, FaultedTicks = faultedTicks
        })));

}
