using System.Text.Json.Serialization;
using Elsa.Workflows.Runtime.Core.Exceptions;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// Creates provider-portable projection values for stable post-commit outbox identities.
/// </summary>
internal static class RuntimePostCommitOutboxIdentity
{
    public const int MaximumLength = 450;
    public const int MaximumProjectionLength = 256;
    private const string ProjectionDigestPrefix = "outbox:projection:sha256:v1:";

    /// <summary>Returns a bounded physical projection without changing the durable logical identity.</summary>
    public static string CreateProjectionValue(string outboxItemId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outboxItemId);
        return outboxItemId.Length <= MaximumProjectionLength
            ? outboxItemId
            : $"{ProjectionDigestPrefix}{RuntimeIdentityDigest.Compute("elsa.outbox.projection", "v1", outboxItemId)}";
    }
}

/// <summary>One accepted trigger request with the state of its delivery. It waits in the outbox until every recipient has it.</summary>
public sealed class RuntimePostCommitOutboxItem
{
    [JsonConstructor]
    public RuntimePostCommitOutboxItem(RuntimeStandaloneIngressSource standaloneIngress, RuntimeSubscriptionDelivery subscriptionDelivery,
        RuntimePostCommitOutboxStatus status, DateTimeOffset? availableAt, int deliveryAttemptCount = 0,
        string? deliveringOwnerId = null, DateTimeOffset? deliveryStartedAt = null, DateTimeOffset? deliveredAt = null,
        string? lastFailureMessage = null, long deliveryFencingToken = 0, DateTimeOffset? deliveryVisibleAfter = null)
    {
        ArgumentNullException.ThrowIfNull(standaloneIngress); ArgumentNullException.ThrowIfNull(subscriptionDelivery);
        ArgumentOutOfRangeException.ThrowIfNegative(deliveryAttemptCount);
        ArgumentOutOfRangeException.ThrowIfNegative(deliveryFencingToken);
        Validate(status, deliveringOwnerId, deliveryStartedAt, deliveredAt, deliveryFencingToken, deliveryVisibleAfter);

        if (subscriptionDelivery.SourceOutboxItemId != standaloneIngress.OutboxItemId || subscriptionDelivery.Scope != standaloneIngress.Scope ||
            subscriptionDelivery.SourceFingerprint != standaloneIngress.Fingerprint)
            throw new ArgumentException("Subscription delivery must belong to this actual source and scope.", nameof(subscriptionDelivery));
        if (standaloneIngress.AdmissionPolicy == RuntimeIngressAdmissionPolicy.RequireAll && subscriptionDelivery.Refusals.Count != 0 ||
            subscriptionDelivery.Recipients.Any(recipient => recipient.TenantId != standaloneIngress.TenantId || recipient.Partition != standaloneIngress.Partition))
            throw new ArgumentException("The accepted cohort violates its source admission policy or scope.", nameof(subscriptionDelivery));
        if (status == RuntimePostCommitOutboxStatus.Delivered && !subscriptionDelivery.IsSettled)
            throw new ArgumentException("Delivery cannot complete before every accepted recipient transfers responsibility, is refused by its target or is cancelled before dispatch.", nameof(status));
        if (status == RuntimePostCommitOutboxStatus.Cancelled &&
            subscriptionDelivery.Progress.Any(item => item.Phase != RuntimeRecipientPhase.CancelledBeforeDispatch))
            throw new ArgumentException("Cancellation cannot discard committed dispatch responsibility.", nameof(status));

        StandaloneIngress = standaloneIngress;
        SubscriptionDelivery = subscriptionDelivery;
        Status = status;
        AvailableAt = availableAt;
        DeliveryAttemptCount = deliveryAttemptCount;
        DeliveringOwnerId = deliveringOwnerId;
        DeliveryStartedAt = deliveryStartedAt;
        DeliveredAt = deliveredAt;
        LastFailureMessage = lastFailureMessage;
        DeliveryFencingToken = deliveryFencingToken;
        DeliveryVisibleAfter = deliveryVisibleAfter;
    }

    public RuntimeStandaloneIngressSource StandaloneIngress { get; }
    public RuntimeSubscriptionDelivery SubscriptionDelivery { get; }
    public RuntimePostCommitOutboxStatus Status { get; }
    public DateTimeOffset? AvailableAt { get; }
    public int DeliveryAttemptCount { get; }
    public string? DeliveringOwnerId { get; }
    public DateTimeOffset? DeliveryStartedAt { get; }
    public DateTimeOffset? DeliveredAt { get; }
    public string? LastFailureMessage { get; }
    public long DeliveryFencingToken { get; }
    public DateTimeOffset? DeliveryVisibleAfter { get; }

    [JsonIgnore] public string OutboxItemId => SubscriptionDelivery.SourceOutboxItemId;
    [JsonIgnore] public DateTimeOffset RecordedAt => StandaloneIngress.RecordedAt;
    [JsonIgnore] public string SourceFingerprint => SubscriptionDelivery.SourceFingerprint;

    /// <summary>When a deliverer may claim the item, or <see langword="null"/> once its delivery has ended.</summary>
    [JsonIgnore]
    public DateTimeOffset? ClaimableAt => Status switch
    {
        RuntimePostCommitOutboxStatus.Delivering => DeliveryVisibleAfter,
        RuntimePostCommitOutboxStatus.Pending or RuntimePostCommitOutboxStatus.FailedRetryable => AvailableAt ?? DateTimeOffset.MinValue,
        _ => null
    };

    public static RuntimePostCommitOutboxItem CreateStandaloneIngress(RuntimeStandaloneIngressSource source, RuntimeSubscriptionDelivery delivery)
    {
        ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(delivery);
        if (delivery.Progress.Any(item => item.Phase != RuntimeRecipientPhase.Pending))
            throw new ArgumentException("New source admission begins with pending recipients.", nameof(delivery));
        return new(source, delivery, RuntimePostCommitOutboxStatus.Pending, source.RecordedAt);
    }

    /// <summary>Providers still own the physical compare/fence and retention acceptance of this immutable transition.</summary>
    public RuntimePostCommitOutboxItem WithSubscriptionDelivery(RuntimeSubscriptionDelivery delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        if (SubscriptionDelivery.SelectionFingerprint != delivery.SelectionFingerprint)
            throw new InvalidOperationException("An accepted complete subscription selection cannot be replaced.");
        foreach (var state in delivery.Progress) _ = SubscriptionDelivery.WithProgress(state);
        if (SubscriptionDelivery.ControlFacts is { } previousFacts)
            (delivery.ControlFacts ?? throw new InvalidOperationException("Source control facts cannot be erased.")).EnsurePreserves(previousFacts);
        return new(StandaloneIngress, delivery, Status, AvailableAt, DeliveryAttemptCount, DeliveringOwnerId, DeliveryStartedAt,
            DeliveredAt, LastFailureMessage, DeliveryFencingToken, DeliveryVisibleAfter);
    }

    /// <summary>Whether <paramref name="other"/> is the same item in the same delivery state, field for field.</summary>
    public bool IsEquivalentTo(RuntimePostCommitOutboxItem? other) =>
        other is not null &&
        StandaloneIngress.IsEquivalentTo(other.StandaloneIngress) &&
        SubscriptionDelivery.IsEquivalentTo(other.SubscriptionDelivery) &&
        Status == other.Status &&
        AvailableAt == other.AvailableAt &&
        DeliveryAttemptCount == other.DeliveryAttemptCount &&
        DeliveringOwnerId == other.DeliveringOwnerId &&
        DeliveryStartedAt == other.DeliveryStartedAt &&
        DeliveredAt == other.DeliveredAt &&
        LastFailureMessage == other.LastFailureMessage &&
        DeliveryFencingToken == other.DeliveryFencingToken &&
        DeliveryVisibleAfter == other.DeliveryVisibleAfter;

    private static void Validate(
        RuntimePostCommitOutboxStatus status,
        string? deliveringOwnerId,
        DateTimeOffset? deliveryStartedAt,
        DateTimeOffset? deliveredAt,
        long deliveryFencingToken,
        DateTimeOffset? deliveryVisibleAfter)
    {
        if (status == RuntimePostCommitOutboxStatus.Delivering)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(deliveringOwnerId);

            if (deliveryStartedAt is null)
                throw new ArgumentException("A delivering outbox item requires a delivery start time.", nameof(deliveryStartedAt));

            if (deliveryFencingToken <= 0 || deliveryVisibleAfter is null)
                throw new ArgumentException("A claimed outbox item requires both a positive fencing token and visibility deadline.", nameof(deliveryFencingToken));
            if (deliveryVisibleAfter <= deliveryStartedAt)
                throw new ArgumentOutOfRangeException(nameof(deliveryVisibleAfter), "Delivery visibility must follow the claim time.");
        }
        else
        {
            if (deliveringOwnerId is not null)
                throw new ArgumentException("Only delivering outbox items can carry active delivery ownership.", nameof(deliveringOwnerId));

            if (deliveryStartedAt is not null)
                throw new ArgumentException("Only delivering outbox items can carry a delivery start time.", nameof(deliveryStartedAt));

            if (deliveryVisibleAfter is not null)
                throw new ArgumentException("Only delivering outbox items can carry a delivery visibility deadline.", nameof(deliveryVisibleAfter));
        }

        if (status == RuntimePostCommitOutboxStatus.Delivered && deliveredAt is null)
            throw new ArgumentException("A delivered outbox item requires a delivered time.", nameof(deliveredAt));

        if (status != RuntimePostCommitOutboxStatus.Delivered && deliveredAt is not null)
            throw new ArgumentException("Only delivered outbox items can carry a delivered time.", nameof(deliveredAt));
    }
}

internal sealed class RuntimePostCommitOutboxClaimRequest
{
    public RuntimePostCommitOutboxClaimRequest(string ownerId, DateTimeOffset now, TimeSpan visibilityTimeout, int limit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(visibilityTimeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        OwnerId = ownerId;
        Now = now;
        VisibilityTimeout = visibilityTimeout;
        Limit = limit;
    }

    public string OwnerId { get; }
    public DateTimeOffset Now { get; }
    public TimeSpan VisibilityTimeout { get; }
    public int Limit { get; }

    /// <summary>The only item to claim, or <see langword="null"/> for the ones that have been due longest.</summary>
    public string? OutboxItemId { get; init; }
}

/// <summary>One deliverer's fenced hold on an item.</summary>
public sealed class RuntimePostCommitOutboxClaim
{
    public RuntimePostCommitOutboxClaim(
        RuntimePostCommitOutboxItem item,
        string ownerId,
        long fencingToken,
        DateTimeOffset claimedAt,
        DateTimeOffset visibleAfter)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        if (fencingToken <= 0)
            throw new ArgumentOutOfRangeException(nameof(fencingToken), "Outbox claim fencing token must be positive.");
        if (visibleAfter <= claimedAt)
            throw new ArgumentOutOfRangeException(nameof(visibleAfter), "Outbox claim visibility must follow the claim time.");

        Item = item;
        OwnerId = ownerId;
        FencingToken = fencingToken;
        ClaimedAt = claimedAt;
        VisibleAfter = visibleAfter;
    }

    public string OutboxItemId => Item.OutboxItemId;
    public RuntimePostCommitOutboxItem Item { get; }
    public string OwnerId { get; }
    public long FencingToken { get; }
    public DateTimeOffset ClaimedAt { get; }
    public DateTimeOffset VisibleAfter { get; }
}

/// <summary>The claim, renewal and completion transitions of an outbox item.</summary>
internal static class RuntimePostCommitOutboxClaimTransitions
{
    /// <summary>How long a failed delivery waits before it is claimable again. Accepted work is retried until its target confirms it.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    public static bool CanClaim(RuntimePostCommitOutboxItem item, RuntimePostCommitOutboxClaimRequest request)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(request);
        return item.ClaimableAt <= request.Now;
    }

    public static RuntimePostCommitOutboxClaim Claim(RuntimePostCommitOutboxItem item, RuntimePostCommitOutboxClaimRequest request)
    {
        if (!CanClaim(item, request))
            throw new InvalidOperationException($"Post-commit outbox item '{item.OutboxItemId}' is not claimable.");

        var token = checked(item.DeliveryFencingToken + 1);
        var visibleAfter = request.Now.Add(request.VisibilityTimeout);
        var claimed = new RuntimePostCommitOutboxItem(item.StandaloneIngress, item.SubscriptionDelivery, RuntimePostCommitOutboxStatus.Delivering,
            item.AvailableAt, item.DeliveryAttemptCount, request.OwnerId, request.Now, deliveredAt: null, item.LastFailureMessage, token, visibleAfter);
        return new(claimed, request.OwnerId, token, request.Now, visibleAfter);
    }

    /// <summary>
    /// Extends <paramref name="claim"/>'s visibility to <paramref name="now"/> plus <paramref name="visibilityTimeout"/>
    /// when it still holds <paramref name="current"/>, and returns the renewed claim; <see langword="null"/> when it does
    /// not. "Holds" is exactly what completion checks: the item is delivering under the claim's owner and fence.
    /// </summary>
    /// <remarks>
    /// The visibility deadline is deliberately not part of the check. A claim that lapsed but that nobody re-claimed still
    /// carries the current fence, and renewing it is safe because a concurrent re-claim advances the fence and every store
    /// applies this transition as a compare-and-set.
    /// </remarks>
    public static RuntimePostCommitOutboxClaim? Renew(
        RuntimePostCommitOutboxItem current,
        RuntimePostCommitOutboxClaim claim,
        DateTimeOffset now,
        TimeSpan visibilityTimeout)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(claim);
        if (visibilityTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(visibilityTimeout), "Outbox claim visibility timeout must be greater than zero.");
        if (!StringComparer.Ordinal.Equals(current.OutboxItemId, claim.OutboxItemId))
            throw new InvalidOperationException($"Post-commit outbox renewal identity does not match claim '{claim.OutboxItemId}'.");
        if (!IsHeldBy(current, claim))
            return null;

        // A clock read behind the claim time must still yield a deadline after it.
        var visibleAfter = (now > claim.ClaimedAt ? now : claim.ClaimedAt).Add(visibilityTimeout);
        var renewed = new RuntimePostCommitOutboxItem(current.StandaloneIngress, current.SubscriptionDelivery, RuntimePostCommitOutboxStatus.Delivering,
            current.AvailableAt, current.DeliveryAttemptCount, current.DeliveringOwnerId, current.DeliveryStartedAt, deliveredAt: null,
            current.LastFailureMessage, current.DeliveryFencingToken, visibleAfter);
        return new(renewed, claim.OwnerId, claim.FencingToken, claim.ClaimedAt, visibleAfter);
    }

    private static bool IsHeldBy(RuntimePostCommitOutboxItem current, RuntimePostCommitOutboxClaim claim) =>
        current.Status == RuntimePostCommitOutboxStatus.Delivering &&
        StringComparer.Ordinal.Equals(current.DeliveringOwnerId, claim.OwnerId) &&
        current.DeliveryFencingToken == claim.FencingToken;

    /// <exception cref="RuntimePostCommitOutboxStaleClaimException">The claim no longer holds the item.</exception>
    public static RuntimePostCommitOutboxItem Complete(RuntimePostCommitOutboxItem current, RuntimePostCommitOutboxClaim claim,
        RuntimePostCommitOutboxDeliveryResult result)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(result);
        if (!StringComparer.Ordinal.Equals(current.OutboxItemId, claim.OutboxItemId))
            throw new InvalidOperationException($"Post-commit outbox completion identity does not match claim '{claim.OutboxItemId}'.");
        if (!IsHeldBy(current, claim))
            throw new RuntimePostCommitOutboxStaleClaimException(claim.OutboxItemId, claim.OwnerId, claim.FencingToken,
                current.DeliveringOwnerId, current.DeliveryFencingToken, current.Status);

        return new(current.StandaloneIngress, current.SubscriptionDelivery, result.Status,
            result.Status == RuntimePostCommitOutboxStatus.FailedRetryable ? result.RecordedAt.Add(RetryDelay) : null,
            // The attempt count is diagnostic, and an unreachable target can be retried for years.
            current.DeliveryAttemptCount == int.MaxValue ? int.MaxValue : current.DeliveryAttemptCount + 1,
            deliveredAt: result.Status == RuntimePostCommitOutboxStatus.Delivered ? result.RecordedAt : null,
            lastFailureMessage: result.FailureMessage, deliveryFencingToken: current.DeliveryFencingToken);
    }
}

/// <summary>How one claimed delivery ended.</summary>
internal sealed class RuntimePostCommitOutboxDeliveryResult
{
    public RuntimePostCommitOutboxDeliveryResult(RuntimePostCommitOutboxStatus status, DateTimeOffset recordedAt, string? failureMessage = null)
    {
        if (status is not (RuntimePostCommitOutboxStatus.Delivered or RuntimePostCommitOutboxStatus.FailedRetryable or RuntimePostCommitOutboxStatus.FailedFinal))
            throw new ArgumentException("A delivery ends delivered or failed.", nameof(status));
        if ((status == RuntimePostCommitOutboxStatus.Delivered) != (failureMessage is null))
            throw new ArgumentException("Exactly the failed delivery results carry a failure message.", nameof(failureMessage));
        Status = status;
        RecordedAt = recordedAt;
        FailureMessage = failureMessage;
    }

    public RuntimePostCommitOutboxStatus Status { get; }
    public DateTimeOffset RecordedAt { get; }
    public string? FailureMessage { get; }
}

public enum RuntimePostCommitOutboxStatus
{
    Pending,
    Delivering,
    Delivered,
    FailedRetryable,
    FailedFinal,
    Cancelled
}
