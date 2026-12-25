using System.Text.Json.Serialization;
using Elsa.Persistence.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Models;

public enum RuntimeRecipientPhase { Pending, DispatchCommitted, TargetAccepted, CancelledBeforeDispatch, TargetRefused }
public enum RuntimeRecipientRecoveryState { None, RetryWaiting, BlockedPolicy, BlockedCapability, FailedFinal, TargetPoisoned }

/// <summary>Immutable responsibility to start one exact recipient, independent of the source handler's lease.</summary>
public sealed class RuntimeDispatchSeal
{
    [JsonConstructor]
    public RuntimeDispatchSeal(string sourceOutboxItemId, string sourceFingerprint, string selectionFingerprint,
        string recipientId, string recipientFingerprint, RuntimeSubscriptionStartIdentity startIdentity, DateTimeOffset committedAt)
    {
        RuntimeDeliveryFingerprint.Text(sourceOutboxItemId, nameof(sourceOutboxItemId));
        RuntimeDeliveryFingerprint.Hash(sourceFingerprint, nameof(sourceFingerprint));
        RuntimeDeliveryFingerprint.Hash(selectionFingerprint, nameof(selectionFingerprint));
        RuntimeDeliveryFingerprint.Text(recipientId, nameof(recipientId));
        RuntimeDeliveryFingerprint.Hash(recipientFingerprint, nameof(recipientFingerprint));
        ArgumentNullException.ThrowIfNull(startIdentity);
        if (startIdentity.SourceOutboxItemId != sourceOutboxItemId) throw new ArgumentException("Seal and start identity must name one source.", nameof(startIdentity));
        if (committedAt == default || committedAt == DateTimeOffset.MaxValue) throw new ArgumentOutOfRangeException(nameof(committedAt));
        SourceOutboxItemId = sourceOutboxItemId; SourceFingerprint = sourceFingerprint; SelectionFingerprint = selectionFingerprint;
        RecipientId = recipientId; RecipientFingerprint = recipientFingerprint; StartIdentity = startIdentity; CommittedAt = committedAt;
    }
    public string SourceOutboxItemId { get; }
    public string SourceFingerprint { get; }
    public string SelectionFingerprint { get; }
    public string RecipientId { get; }
    public string RecipientFingerprint { get; }
    public RuntimeSubscriptionStartIdentity StartIdentity { get; }
    public DateTimeOffset CommittedAt { get; }
    [JsonIgnore] public string Fingerprint => RuntimeDeliveryFingerprint.Compute("elsa.runtime.dispatch-seal.v1", this);
    public bool IsEquivalentTo(RuntimeDispatchSeal? other) => other is not null && Fingerprint == other.Fingerprint;
}

/// <summary>The actor whose birth proves that a recipient started; the owning provider must verify that evidence.</summary>
public sealed class RuntimeTargetAcceptanceReceipt
{
    [JsonConstructor]
    public RuntimeTargetAcceptanceReceipt(string recipientId, string sealFingerprint, RuntimeSubscriptionStartIdentity startIdentity,
        WorkflowExecutableIdentity material, string actorReference, DateTimeOffset observedAt)
    {
        RuntimeDeliveryFingerprint.Text(recipientId, nameof(recipientId)); RuntimeDeliveryFingerprint.Hash(sealFingerprint, nameof(sealFingerprint));
        ArgumentNullException.ThrowIfNull(startIdentity); ArgumentNullException.ThrowIfNull(material);
        RuntimeDeliveryFingerprint.Text(actorReference, nameof(actorReference));
        if (observedAt == default || observedAt == DateTimeOffset.MaxValue) throw new ArgumentOutOfRangeException(nameof(observedAt));
        RecipientId = recipientId; SealFingerprint = sealFingerprint; StartIdentity = startIdentity;
        Material = material; ActorReference = actorReference; ObservedAt = observedAt;
    }
    public string RecipientId { get; }
    public string SealFingerprint { get; }
    public RuntimeSubscriptionStartIdentity StartIdentity { get; }
    public WorkflowExecutableIdentity Material { get; }
    public string ActorReference { get; }
    public DateTimeOffset ObservedAt { get; }
    public bool IsEquivalentTo(RuntimeTargetAcceptanceReceipt? other) => other is not null &&
        RuntimeDeliveryFingerprint.Compute("elsa.runtime.target-receipt.v1", this) == RuntimeDeliveryFingerprint.Compute("elsa.runtime.target-receipt.v1", other);
}

/// <summary>Monotonic recipient responsibility, with operational failures separate from its phase.</summary>
public sealed class RuntimeRecipientProgress
{
    [JsonConstructor]
    public RuntimeRecipientProgress(string recipientId, RuntimeRecipientPhase phase, RuntimeDispatchSeal? seal = null,
        RuntimeTargetAcceptanceReceipt? receipt = null, int attemptCount = 0, DateTimeOffset? retryAt = null,
        string? lastFailureCode = null, RuntimeRecipientRecoveryState recoveryState = RuntimeRecipientRecoveryState.None)
    {
        RuntimeDeliveryFingerprint.Text(recipientId, nameof(recipientId));
        if (!Enum.IsDefined(phase)) throw new ArgumentOutOfRangeException(nameof(phase));
        if (!Enum.IsDefined(recoveryState)) throw new ArgumentOutOfRangeException(nameof(recoveryState));
        if (attemptCount < 0) throw new ArgumentOutOfRangeException(nameof(attemptCount));
        if (lastFailureCode is not null) RuntimeDeliveryFingerprint.Text(lastFailureCode, nameof(lastFailureCode));
        var sealedPhase = phase is RuntimeRecipientPhase.DispatchCommitted or RuntimeRecipientPhase.TargetAccepted or RuntimeRecipientPhase.TargetRefused;
        if (sealedPhase != (seal is not null) || (phase == RuntimeRecipientPhase.TargetAccepted) != (receipt is not null))
            throw new ArgumentException("Recipient phase requires its exact seal and acceptance receipt.", nameof(phase));
        if (seal is not null && seal.RecipientId != recipientId || receipt is not null &&
            (receipt.RecipientId != recipientId || receipt.SealFingerprint != seal!.Fingerprint || !receipt.StartIdentity.IsEquivalentTo(seal.StartIdentity)))
            throw new ArgumentException("Recipient progress must preserve the same sealed identity.", nameof(seal));
        RecipientId = recipientId; Phase = phase; Seal = seal; Receipt = receipt; AttemptCount = attemptCount;
        RetryAt = retryAt; LastFailureCode = lastFailureCode; RecoveryState = recoveryState;
    }
    public string RecipientId { get; }
    public RuntimeRecipientPhase Phase { get; }
    public RuntimeDispatchSeal? Seal { get; }
    public RuntimeTargetAcceptanceReceipt? Receipt { get; }
    public int AttemptCount { get; }
    public DateTimeOffset? RetryAt { get; }
    public string? LastFailureCode { get; }
    public RuntimeRecipientRecoveryState RecoveryState { get; }

    /// <summary>Whether this recipient's outcome is final: it started, was cancelled, or its target refused it.</summary>
    [JsonIgnore]
    internal bool IsSettled => Phase is not (RuntimeRecipientPhase.Pending or RuntimeRecipientPhase.DispatchCommitted);

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal RuntimePreparedStartAttempt? PreparedStartAttempt { get; init; }

    public RuntimeRecipientProgress CommitDispatch(RuntimeDispatchSeal seal)
    {
        ArgumentNullException.ThrowIfNull(seal);
        if (Phase == RuntimeRecipientPhase.CancelledBeforeDispatch) throw new InvalidOperationException("A cancelled recipient cannot commit dispatch.");
        if (Seal is not null)
        {
            if (!Seal.IsEquivalentTo(seal)) throw new InvalidOperationException("A committed dispatch seal cannot be replaced.");
            return this;
        }
        return new(RecipientId, RuntimeRecipientPhase.DispatchCommitted, seal, null, AttemptCount, RetryAt, LastFailureCode, RecoveryState);
    }

    public RuntimeRecipientProgress AcceptTarget(RuntimeTargetAcceptanceReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (Seal is null) throw new InvalidOperationException("Target acceptance requires committed dispatch responsibility.");
        if (Receipt is not null)
        {
            if (!Receipt.IsEquivalentTo(receipt)) throw new InvalidOperationException("A physical target receipt cannot be replaced.");
            return this;
        }
        return new(RecipientId, RuntimeRecipientPhase.TargetAccepted, Seal, receipt, AttemptCount) { PreparedStartAttempt = PreparedStartAttempt };
    }

    /// <summary>Settles a recipient whose start the workflow's activation strategy refused, because another run was active.</summary>
    internal RuntimeRecipientProgress RefuseTarget() => Phase == RuntimeRecipientPhase.DispatchCommitted
        ? new(RecipientId, RuntimeRecipientPhase.TargetRefused, Seal, attemptCount: AttemptCount, lastFailureCode: "target-already-running") { PreparedStartAttempt = PreparedStartAttempt }
        : throw new InvalidOperationException("Only a committed dispatch can be refused by its target.");

    internal RuntimeRecipientProgress WithPreparedStartAttempt(RuntimePreparedStartAttempt attempt) =>
        new(RecipientId, Phase, Seal, Receipt, AttemptCount, RetryAt, LastFailureCode, RecoveryState)
        { PreparedStartAttempt = attempt };

    public RuntimeRecipientProgress CancelPending() => Phase == RuntimeRecipientPhase.Pending
        ? new(RecipientId, RuntimeRecipientPhase.CancelledBeforeDispatch, attemptCount: AttemptCount)
        : this;
}

/// <summary>Frozen complete evaluated selection plus monotonic progress. Does not itself grant physical admission.</summary>
public sealed class RuntimeSubscriptionDelivery
{
    public const int CurrentVersion = 1;
    [JsonConstructor]
    public RuntimeSubscriptionDelivery(int version, string sourceOutboxItemId, string sourceFingerprint, PersistenceScope scope,
        IReadOnlyList<RuntimeSubscriptionRecipient> recipients, IReadOnlyList<RuntimeSubscriptionRefusal> refusals,
        IReadOnlyList<RuntimeRecipientProgress> progress, string? selectionFingerprint = null,
        RuntimeIngressWaitCandidate? waitCandidate = null)
    {
        if (version != CurrentVersion) throw new NotSupportedException($"Subscription delivery version '{version}' is unsupported.");
        RuntimeDeliveryFingerprint.Text(sourceOutboxItemId, nameof(sourceOutboxItemId)); RuntimeDeliveryFingerprint.Hash(sourceFingerprint, nameof(sourceFingerprint));
        ArgumentNullException.ThrowIfNull(scope); ArgumentNullException.ThrowIfNull(recipients);
        ArgumentNullException.ThrowIfNull(refusals); ArgumentNullException.ThrowIfNull(progress);
        if (recipients.Any(item => item is null) || refusals.Any(item => item is null) || progress.Any(item => item is null))
            throw new ArgumentException("Delivery collections cannot contain null entries.");
        var accepted = recipients.OrderBy(item => item.SubscriptionId, StringComparer.Ordinal).ToArray();
        var refused = refusals.OrderBy(item => item.SubscriptionId, StringComparer.Ordinal).ToArray();
        if (accepted.Select(item => item.SubscriptionId).Concat(refused.Select(item => item.SubscriptionId)).Distinct(StringComparer.Ordinal).Count() != accepted.Length + refused.Length ||
            accepted.Select(item => item.RecipientId).Distinct(StringComparer.Ordinal).Count() != accepted.Length)
            throw new ArgumentException("Every evaluated subscription and accepted recipient must have one identity.");
        if (accepted.Any(item => item.StartIdentity.SourceOutboxItemId != sourceOutboxItemId || item.StartIdentity.Scope != scope))
            throw new ArgumentException("Every accepted identity must name this exact source and scope.", nameof(recipients));
        var states = progress.OrderBy(item => item.RecipientId, StringComparer.Ordinal).ToArray();
        if (!states.Select(item => item.RecipientId).SequenceEqual(accepted.Select(item => item.RecipientId).Order(StringComparer.Ordinal), StringComparer.Ordinal))
            throw new ArgumentException("Progress must contain exactly the accepted recipients.", nameof(progress));
        Version = version; SourceOutboxItemId = sourceOutboxItemId; SourceFingerprint = sourceFingerprint; Scope = scope;
        Recipients = Array.AsReadOnly(accepted); Refusals = Array.AsReadOnly(refused); Progress = Array.AsReadOnly(states);
        WaitCandidate = waitCandidate;
        SelectionFingerprint = RuntimeDeliveryFingerprint.Compute("elsa.runtime.subscription-selection.v1",
            new { version, sourceOutboxItemId, sourceFingerprint, scope, recipients = Recipients, refusals = Refusals, waitCandidate });
        if (selectionFingerprint is not null && selectionFingerprint != SelectionFingerprint)
            throw new ArgumentException("The saved selection fingerprint differs from its complete immutable selection.", nameof(selectionFingerprint));
        foreach (var state in states)
        {
            var recipient = accepted.Single(item => item.RecipientId == state.RecipientId);
            if (state.Seal is { } seal && (seal.SourceOutboxItemId != sourceOutboxItemId || seal.SourceFingerprint != sourceFingerprint ||
                seal.SelectionFingerprint != SelectionFingerprint || !seal.StartIdentity.IsEquivalentTo(recipient.StartIdentity)))
                throw new ArgumentException("A dispatch seal must belong to this exact accepted selection.", nameof(progress));
            if (state.PreparedStartAttempt is { } attempt &&
                (state.Seal is null || attempt.Identity.Tenant != (recipient.TenantId ?? PersistenceScope.DefaultValue)))
                throw new ArgumentException("A prepared start attempt differs from the accepted recipient.", nameof(progress));
            if (state.Receipt is not { } receipt) continue;
            if (receipt.Material != recipient.Material)
                throw new ArgumentException("A target receipt must preserve the exact accepted material.", nameof(progress));
            if (state.PreparedStartAttempt is not { Disarmed: false } birth || receipt.ActorReference != birth.Identity.ActorReference)
                throw new ArgumentException("A prepared start receipt must name its exact accepted attempt.", nameof(progress));
        }
    }
    public int Version { get; }
    public string SourceOutboxItemId { get; }
    public string SourceFingerprint { get; }
    public PersistenceScope Scope { get; }
    public IReadOnlyList<RuntimeSubscriptionRecipient> Recipients { get; }
    public IReadOnlyList<RuntimeSubscriptionRefusal> Refusals { get; }
    public IReadOnlyList<RuntimeRecipientProgress> Progress { get; }
    public string SelectionFingerprint { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuntimeIngressWaitCandidate? WaitCandidate { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuntimeIngressControlFacts? ControlFacts { get; init; }
    [JsonIgnore] public bool IsSettled => Progress.All(item => item.IsSettled);

    public RuntimeSubscriptionDelivery WithControlFacts(RuntimeIngressControlFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (ControlFacts is not null) facts.EnsurePreserves(ControlFacts);
        return new(Version, SourceOutboxItemId, SourceFingerprint, Scope, Recipients, Refusals, Progress, SelectionFingerprint, WaitCandidate)
            { ControlFacts = facts };
    }

    public RuntimeSubscriptionDelivery WithProgress(RuntimeRecipientProgress replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        var current = Progress.SingleOrDefault(item => item.RecipientId == replacement.RecipientId)
            ?? throw new ArgumentException("No selected recipient has this identity.", nameof(replacement));
        if (replacement.AttemptCount < current.AttemptCount || current.Phase == RuntimeRecipientPhase.Pending &&
            replacement.Phase is RuntimeRecipientPhase.TargetAccepted or RuntimeRecipientPhase.TargetRefused)
            throw new InvalidOperationException("Progress cannot lose attempts or skip committed dispatch responsibility.");
        if (current.IsSettled && replacement.Phase != current.Phase ||
            current.Seal is { } seal && (replacement.Seal is null || !seal.IsEquivalentTo(replacement.Seal)) ||
            current.Receipt is { } receipt && (replacement.Receipt is null || !receipt.IsEquivalentTo(replacement.Receipt)))
            throw new InvalidOperationException("Recipient progress cannot erase a committed dispatch or a final outcome.");
        if (replacement.PreparedStartAttempt != current.PreparedStartAttempt &&
            (current.Receipt is not null || replacement.PreparedStartAttempt is not { } next || !next.Follows(current.PreparedStartAttempt)))
            throw new InvalidOperationException("Prepared start progress must advance from its exact prior attempt.");
        return new(Version, SourceOutboxItemId, SourceFingerprint, Scope, Recipients, Refusals,
            Progress.Select(item => item.RecipientId == replacement.RecipientId ? replacement : item).ToArray(), SelectionFingerprint, WaitCandidate)
            { ControlFacts = ControlFacts };
    }

    public bool IsEquivalentTo(RuntimeSubscriptionDelivery? other) => other is not null &&
        RuntimeDeliveryFingerprint.Compute("elsa.runtime.subscription-delivery.v1", this) == RuntimeDeliveryFingerprint.Compute("elsa.runtime.subscription-delivery.v1", other);
}
