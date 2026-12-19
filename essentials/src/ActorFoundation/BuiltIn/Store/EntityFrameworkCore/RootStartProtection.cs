using System.Data.Common;
using System.Text;
using System.Text.Json.Serialization;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Contracts;

namespace Kernel.Foundation.Hosting;

/// <summary>An exact root prepared by the built-in protected admission path.</summary>
public sealed record PendingRootStart(string Tenant, ActorRef Actor, string Type, string TypeData, string Issuance)
{
    internal const string IssuancePrefix = "held-root/1.";

    /// <summary>Identifies which proof reader handles an opaque issuance. The reader still validates it.</summary>
    public static bool OwnsIssuance(string issuance) => issuance.StartsWith(IssuancePrefix, StringComparison.Ordinal);
}

/// <summary>Protects the selected executable after preparation commits and before its root is admitted.</summary>
public delegate ValueTask<bool> ProtectRootStartAsync(PendingRootStart start, CancellationToken cancellationToken);

/// <summary>
/// Protects the selected executable and admits its root on the protector's own PostgreSQL transaction. The protector
/// calls <paramref name="admit"/> with that transaction after it holds its publication locks. A false result, from
/// <paramref name="admit"/> or from the protector, means nothing was committed. <paramref name="budget"/> bounds the work
/// before COMMIT, and COMMIT observes <paramref name="caller"/>. An exception means the outcome is not known.
/// </summary>
public delegate ValueTask<bool> ProtectAndAdmitRootStartAsync(PendingRootStart start,
    Func<DbTransaction, CancellationToken, ValueTask<bool>> admit, CancellationToken budget, CancellationToken caller);

/// <summary>Admits a protected workflow root on an installed provider bound to one tenant and actor type.</summary>
public interface IProtectedRootStarts
{
    /// <summary>Returns after durable admission without holding a caller or waiting for the actor to answer.</summary>
    ValueTask<Admission> StartAsync(string operationId, Kernel.Foundation.Contracts.StartSpec spec, CancellationToken cancellationToken = default);
}

/// <summary>What the durable Foundation state establishes about the exact prepared root.</summary>
public enum RootStartProof
{
    Unresolved,
    BirthRetired,
    PreparationDisarmed
}

/// <summary>The physically observed disposition of one exact provider-issued preparation.</summary>
public enum PreparedRootStartDisposition { Unresolved, Accepted, Disarmed }

/// <summary>Trusted host composition for privately qualifying a source-owned protected start.</summary>
public interface IPreparedRootStartHandoff
{
    ValueTask<Admission> StartAsync(string operationId, Kernel.Foundation.Contracts.StartSpec spec, ProtectRootStartAsync protect, CancellationToken cancellationToken = default);
    ValueTask<PreparedRootStartDisposition> ObserveAsync(ActorRef actor, string issuance, CancellationToken cancellationToken = default);

    /// <summary>Reads the first retained response for an exact signed birth and its private response key.</summary>
    ValueTask<PreparedRootResponse?> ReadResponseAsync(ActorRef actor, string issuance, string key,
        CancellationToken cancellationToken = default) => ValueTask.FromResult<PreparedRootResponse?>(null);

    /// <summary>Transfers an exact persisted source to its ordinary Foundation waits and returns the durable receipt.</summary>
    ValueTask<PreparedWaitReceipt> DeliverWaitsAsync(string operation, string sourceDigest, IReadOnlyList<PreparedWaitDelivery> deliveries, bool allowNew,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromException<PreparedWaitReceipt>(new NotSupportedException("This Foundation owner does not support prepared wait delivery."));

    /// <summary>
    /// Whether this scope has a root whose birth carries the <c>executable</c> label <paramref name="executable"/> and that is
    /// not retired, a birth whose first turn has not run included. Null when the store could not tell.
    /// </summary>
    ValueTask<bool?> HasLiveExecutableAsync(string executable, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<bool?>(null);
}

internal sealed class BoundPreparedRootStartHandoff(
    Func<ProtectRootStartAsync, IProtectedRootStarts> bind,
    Func<ActorRef, string, CancellationToken, Task<bool>> accepted,
    Func<ActorRef, string, CancellationToken, Task<RootStartProof>> lifetime,
    Func<ActorRef, string, string, CancellationToken, Task<PreparedRootResponse?>> readResponse,
    Func<string, string, IReadOnlyList<PreparedWaitDelivery>, bool, CancellationToken, Task<PreparedWaitReceipt>> deliverWaits,
    Func<string, CancellationToken, Task<bool?>> liveExecutable) : IPreparedRootStartHandoff
{
    public async ValueTask<bool?> HasLiveExecutableAsync(string executable, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(executable);
        return await liveExecutable(executable, cancellationToken);
    }

    public ValueTask<Admission> StartAsync(string operationId, Kernel.Foundation.Contracts.StartSpec spec, ProtectRootStartAsync protect, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(protect);
        return bind(protect).StartAsync(operationId, spec, cancellationToken);
    }

    public ValueTask<PreparedRootResponse?> ReadResponseAsync(ActorRef actor, string issuance, string key,
        CancellationToken cancellationToken = default) =>
        key is { Length: 64 } && key.All(char.IsAsciiHexDigitLower)
            ? new(readResponse(actor, issuance, key, cancellationToken))
            : ValueTask.FromResult<PreparedRootResponse?>(null);

    public ValueTask<PreparedWaitReceipt> DeliverWaitsAsync(string operation, string sourceDigest, IReadOnlyList<PreparedWaitDelivery> deliveries, bool allowNew,
        CancellationToken cancellationToken = default) => new(deliverWaits(operation, sourceDigest, deliveries, allowNew, cancellationToken));

    public async ValueTask<PreparedRootStartDisposition> ObserveAsync(ActorRef actor, string issuance, CancellationToken cancellationToken = default)
    {
        if (await accepted(actor, issuance, cancellationToken)) return PreparedRootStartDisposition.Accepted;
        return await lifetime(actor, issuance, cancellationToken) switch
        {
            RootStartProof.BirthRetired => PreparedRootStartDisposition.Accepted,
            RootStartProof.PreparationDisarmed => PreparedRootStartDisposition.Disarmed,
            _ => PreparedRootStartDisposition.Unresolved
        };
    }
}

/// <summary>The first committed response for an exact prepared root.</summary>
/// <remarks>A present response with no payload exceeded the provider's bound. An absent response is a committed end.</remarks>
public sealed record PreparedRootResponse(long CapturedAt, bool Present, byte[]? Payload);

/// <summary>One exact wait key and detached input, or a key which must have no live matches.</summary>
/// <param name="Key">The unqualified subscription key.</param>
/// <param name="Payload">The exact detached input, or null to check authority without delivering.</param>
/// <param name="RequiredWaitSuffix">The attestation required on every matched wait. A probe without one must match nothing.</param>
public sealed record PreparedWaitDelivery(string Key, string? Payload, string? RequiredWaitSuffix = null)
{
    /// <summary>A second exact attestation for the same authority during a producer transition.</summary>
    /// <remarks>Only the trusted delivery adapter supplies this during selection. The primary attestation
    /// remains the canonical receipt identity across versions of that adapter.</remarks>
    [JsonIgnore]
    public string? AlternateWaitSuffix { get; init; }

    /// <summary>The bound on the exact delivered key and checked aliases per request.</summary>
    public const int MaxKeys = 17;

    /// <summary>Checks the same detached-content bounds used by the provider before selecting any waits.</summary>
    public static bool FitsEnvelope(IReadOnlyList<PreparedWaitDelivery> deliveries) =>
        deliveries.Count is >= 1 and <= MaxKeys &&
        deliveries.All(delivery => delivery is { Key: not null } && FoundationMetadataLimits.FitsLiveWaitName(delivery.Key) &&
            (delivery.Payload is not { } payload || RootAdmissionWire.FitsRetainedEventPayload(payload)) &&
            (delivery.RequiredWaitSuffix is null || delivery.RequiredWaitSuffix.Length > 0 &&
                FoundationMetadataLimits.FitsLiveWaitName(delivery.RequiredWaitSuffix)) &&
            (delivery.AlternateWaitSuffix is null || delivery.RequiredWaitSuffix is not null &&
                delivery.AlternateWaitSuffix.Length > 0 && FoundationMetadataLimits.FitsLiveWaitName(delivery.AlternateWaitSuffix))) &&
        deliveries.Select(delivery => delivery.Key).Distinct(StringComparer.Ordinal).Count() == deliveries.Count &&
        deliveries.Where(delivery => delivery.Payload is not null).Sum(delivery => (long)Encoding.UTF8.GetByteCount(delivery.Payload!)) <=
            FoundationMetadataLimits.EventContentBytes;
}

/// <summary>The provider found incompatible physical waits and did not commit any part of the requested cohort.</summary>
public sealed class PreparedWaitAuthorityConflictException : NotSupportedException
{
    internal PreparedWaitAuthorityConflictException()
        : base("A committed wait lacks the exact route authority required by the source.") { }
}

/// <summary>The same immutable cohort receipt is returned after a lost acknowledgement, including for an empty cohort.</summary>
public sealed record PreparedWaitReceipt(string CohortDigest, int Count);
