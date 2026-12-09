using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Globalization;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Exceptions;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// Creates provider-portable projection values for stable post-commit outbox identities.
/// </summary>
public static class RuntimePostCommitOutboxIdentity
{
    public const int MaximumLength = 450;
    public const int MaximumProjectionLength = 256;
    private const string ProjectionDigestPrefix = "outbox:projection:sha256:v1:";

    /// <summary>Preserves the durable logical identity format used by existing replay markers and providers.</summary>
    public static string CreateLogicalValue(string commitId, string intentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commitId);
        ArgumentException.ThrowIfNullOrWhiteSpace(intentId);
        return $"{commitId}:{intentId}";
    }

    /// <summary>Returns a bounded physical projection without changing the durable logical identity.</summary>
    public static string CreateProjectionValue(string outboxItemId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outboxItemId);
        return outboxItemId.Length <= MaximumProjectionLength
            ? outboxItemId
            : $"{ProjectionDigestPrefix}{RuntimeIdentityDigest.Compute("elsa.outbox.projection", "v1", outboxItemId)}";
    }
}

/// <summary>
/// Durable delivery state for a post-commit intent. Intent payloads are delivered only after checkpoint commit.
/// </summary>
public sealed class RuntimePostCommitOutboxItem
{
    public RuntimePostCommitOutboxItem(
        string outboxItemId,
        RuntimePostCommitIntent intent,
        RuntimePostCommitOutboxStatus status,
        DateTimeOffset recordedAt,
        DateTimeOffset? availableAt,
        RuntimePostCommitRetryPolicy? retryPolicy = null,
        int deliveryAttemptCount = 0,
        string? deliveringOwnerId = null,
        DateTimeOffset? deliveryStartedAt = null,
        DateTimeOffset? deliveredAt = null,
        string? lastFailureMessage = null,
        IReadOnlyDictionary<string, string>? metadata = null,
        long deliveryFencingToken = 0,
        DateTimeOffset? deliveryVisibleAfter = null)
        : this(outboxItemId, intent, status, recordedAt, availableAt, retryPolicy, deliveryAttemptCount,
            deliveringOwnerId, deliveryStartedAt, deliveredAt, lastFailureMessage, metadata,
            deliveryFencingToken, deliveryVisibleAfter, null, null, null)
    {
    }

    /// <summary>Reads additive delivery protocol state while retaining the original CLR constructor.</summary>
    public RuntimePostCommitOutboxItem(
        string outboxItemId,
        RuntimePostCommitIntent intent,
        RuntimePostCommitOutboxStatus status,
        DateTimeOffset recordedAt,
        DateTimeOffset? availableAt,
        RuntimePostCommitRetryPolicy? retryPolicy,
        int deliveryAttemptCount,
        string? deliveringOwnerId,
        DateTimeOffset? deliveryStartedAt,
        DateTimeOffset? deliveredAt,
        string? lastFailureMessage,
        IReadOnlyDictionary<string, string>? metadata,
        long deliveryFencingToken,
        DateTimeOffset? deliveryVisibleAfter,
        int? stimulusDeliveryProtocolVersion,
        PersistenceScope? stimulusDeliverySourceScope,
        StimulusDeliverySnapshot? recipientSnapshot)
        : this(outboxItemId, intent ?? throw new ArgumentNullException(nameof(intent)), status, recordedAt, availableAt,
            retryPolicy, deliveryAttemptCount, deliveringOwnerId, deliveryStartedAt, deliveredAt, lastFailureMessage,
            metadata, deliveryFencingToken, deliveryVisibleAfter, stimulusDeliveryProtocolVersion, stimulusDeliverySourceScope,
            recipientSnapshot, null, null, null)
    {
    }

    /// <summary>Source-discriminated wire; absent additive members preserve historical workflow serialization.</summary>
    public RuntimePostCommitOutboxItem(string outboxItemId, RuntimePostCommitIntent? intent,
        RuntimePostCommitOutboxStatus status, DateTimeOffset recordedAt, DateTimeOffset? availableAt,
        RuntimePostCommitRetryPolicy? retryPolicy, int deliveryAttemptCount, string? deliveringOwnerId,
        DateTimeOffset? deliveryStartedAt, DateTimeOffset? deliveredAt, string? lastFailureMessage,
        IReadOnlyDictionary<string, string>? metadata, long deliveryFencingToken, DateTimeOffset? deliveryVisibleAfter,
        int? stimulusDeliveryProtocolVersion, PersistenceScope? stimulusDeliverySourceScope, StimulusDeliverySnapshot? recipientSnapshot,
        RuntimeStandaloneIngressSource? standaloneIngress, int? subscriptionDeliveryProtocolVersion,
        RuntimeSubscriptionDelivery? subscriptionDelivery)
        : this(outboxItemId, intent, status, recordedAt, availableAt, retryPolicy, deliveryAttemptCount, deliveringOwnerId,
            deliveryStartedAt, deliveredAt, lastFailureMessage, metadata, deliveryFencingToken, deliveryVisibleAfter,
            stimulusDeliveryProtocolVersion, stimulusDeliverySourceScope, recipientSnapshot, standaloneIngress,
            subscriptionDeliveryProtocolVersion, subscriptionDelivery, null)
    { }

    /// <summary>Source-discriminated wire; absent additive members preserve historical workflow serialization.</summary>
    [JsonConstructor]
    public RuntimePostCommitOutboxItem(string outboxItemId, RuntimePostCommitIntent? intent,
        RuntimePostCommitOutboxStatus status, DateTimeOffset recordedAt, DateTimeOffset? availableAt,
        RuntimePostCommitRetryPolicy? retryPolicy, int deliveryAttemptCount, string? deliveringOwnerId,
        DateTimeOffset? deliveryStartedAt, DateTimeOffset? deliveredAt, string? lastFailureMessage,
        IReadOnlyDictionary<string, string>? metadata, long deliveryFencingToken, DateTimeOffset? deliveryVisibleAfter,
        int? stimulusDeliveryProtocolVersion, PersistenceScope? stimulusDeliverySourceScope, StimulusDeliverySnapshot? recipientSnapshot,
        RuntimeStandaloneIngressSource? standaloneIngress, int? subscriptionDeliveryProtocolVersion,
        RuntimeSubscriptionDelivery? subscriptionDelivery, IReadOnlyDictionary<string, JsonElement>? savedStimulusStarts)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outboxItemId);
        if ((intent is null) == (standaloneIngress is null))
            throw new ArgumentException("Exactly one actual workflow intent or standalone ingress source is required.", nameof(intent));

        if (deliveryAttemptCount < 0)
            throw new ArgumentOutOfRangeException(nameof(deliveryAttemptCount), "Delivery attempt count cannot be negative.");
        if (deliveryFencingToken < 0)
            throw new ArgumentOutOfRangeException(nameof(deliveryFencingToken), "Delivery fencing token cannot be negative.");

        Validate(status, deliveringOwnerId, deliveryStartedAt, deliveredAt, deliveryFencingToken, deliveryVisibleAfter);

        if (stimulusDeliveryProtocolVersion is not null and not StimulusDeliverySnapshot.CurrentVersion)
            throw new ArgumentOutOfRangeException(nameof(stimulusDeliveryProtocolVersion));
        if (stimulusDeliveryProtocolVersion is not null && stimulusDeliverySourceScope is null)
            throw new ArgumentException("A declared recipient protocol requires its committed persistence scope.", nameof(stimulusDeliverySourceScope));
        if (recipientSnapshot is not null && (stimulusDeliveryProtocolVersion != recipientSnapshot.Version ||
            recipientSnapshot.SourceOutboxItemId != outboxItemId || recipientSnapshot.Scope.PersistenceScope != stimulusDeliverySourceScope ||
            intent is null || recipientSnapshot.IntentFingerprint != RuntimeCheckpointCommitFingerprint.ComputeIntent(intent)))
            throw new ArgumentException("The recipient snapshot does not belong to this declared source protocol.", nameof(recipientSnapshot));

        if (subscriptionDeliveryProtocolVersion is not null and not RuntimeSubscriptionDelivery.CurrentVersion)
            throw new NotSupportedException("The subscription delivery protocol version is unsupported.");
        if (standaloneIngress is not null && (outboxItemId != standaloneIngress.OutboxItemId || recordedAt != standaloneIngress.RecordedAt ||
            stimulusDeliveryProtocolVersion is not null || stimulusDeliverySourceScope is not null || recipientSnapshot is not null ||
            subscriptionDeliveryProtocolVersion != RuntimeSubscriptionDelivery.CurrentVersion || subscriptionDelivery is null ||
            subscriptionDelivery.Recipients.Count == 0))
            throw new ArgumentException("Standalone ingress requires its exact source identity and a complete nonempty accepted selection.", nameof(standaloneIngress));
        if (intent is not null && subscriptionDeliveryProtocolVersion is not null && stimulusDeliverySourceScope is null)
            throw new ArgumentException("Workflow subscription delivery requires its actual committed source scope.", nameof(subscriptionDeliveryProtocolVersion));
        if (subscriptionDelivery is not null && (subscriptionDeliveryProtocolVersion != subscriptionDelivery.Version ||
            subscriptionDelivery.SourceOutboxItemId != outboxItemId || subscriptionDelivery.Scope != (standaloneIngress?.Scope ?? stimulusDeliverySourceScope) ||
            subscriptionDelivery.SourceFingerprint != (standaloneIngress?.Fingerprint ?? RuntimeCheckpointCommitFingerprint.ComputeIntent(intent!))))
            throw new ArgumentException("Subscription delivery must belong to this actual source and scope.", nameof(subscriptionDelivery));
        if (standaloneIngress is not null && (standaloneIngress.AdmissionPolicy == RuntimeIngressAdmissionPolicy.RequireAll && subscriptionDelivery!.Refusals.Count != 0 ||
            subscriptionDelivery!.Recipients.Any(recipient => recipient.TenantId != standaloneIngress.TenantId || recipient.Partition != standaloneIngress.Partition)))
            throw new ArgumentException("The accepted cohort violates its source admission policy or scope.", nameof(subscriptionDelivery));
        if (subscriptionDeliveryProtocolVersion is not null && status == RuntimePostCommitOutboxStatus.Delivered && subscriptionDelivery?.IsSettled != true)
            throw new ArgumentException("Delivery cannot complete before every accepted recipient transfers responsibility or is cancelled before dispatch.", nameof(status));
        if (subscriptionDeliveryProtocolVersion is not null && status == RuntimePostCommitOutboxStatus.Cancelled &&
            (subscriptionDelivery is null || subscriptionDelivery.Progress.Any(item => item.Phase != RuntimeRecipientPhase.CancelledBeforeDispatch) ||
             subscriptionDelivery.WaitDelivery?.IsSettled == false))
            throw new ArgumentException("Cancellation cannot discard committed dispatch responsibility.", nameof(status));

        StimulusDeliveryProtocolVersion = stimulusDeliveryProtocolVersion;
        StimulusDeliverySourceScope = stimulusDeliverySourceScope;
        RecipientSnapshot = recipientSnapshot;
        OutboxItemId = outboxItemId;
        Intent = intent;
        Status = status;
        RecordedAt = recordedAt;
        AvailableAt = availableAt;
        RetryPolicy = retryPolicy ?? RuntimePostCommitRetryPolicy.None;
        DeliveryAttemptCount = deliveryAttemptCount;
        DeliveringOwnerId = deliveringOwnerId;
        DeliveryStartedAt = deliveryStartedAt;
        DeliveredAt = deliveredAt;
        LastFailureMessage = lastFailureMessage;
        Metadata = RuntimeModelMetadata.Snapshot(metadata);
        DeliveryFencingToken = deliveryFencingToken;
        DeliveryVisibleAfter = deliveryVisibleAfter;
        StandaloneIngress = standaloneIngress;
        SubscriptionDeliveryProtocolVersion = subscriptionDeliveryProtocolVersion;
        SubscriptionDelivery = subscriptionDelivery;
        if (savedStimulusStarts is { Count: > 0 } && (recipientSnapshot is null || intent?.IdempotencyKey is null || standaloneIngress is not null))
            throw new ArgumentException("Saved start commands require an actual ordinary source and immutable cohort.", nameof(savedStimulusStarts));
        SavedStimulusStarts = savedStimulusStarts?.ToFrozenDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal);
    }

    public string OutboxItemId { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuntimePostCommitIntent? Intent { get; }
    public RuntimePostCommitOutboxStatus Status { get; }
    public DateTimeOffset RecordedAt { get; }
    public DateTimeOffset? AvailableAt { get; }
    public RuntimePostCommitRetryPolicy RetryPolicy { get; }
    public int DeliveryAttemptCount { get; }
    public string? DeliveringOwnerId { get; }
    public DateTimeOffset? DeliveryStartedAt { get; }
    public DateTimeOffset? DeliveredAt { get; }
    public string? LastFailureMessage { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }
    public long DeliveryFencingToken { get; }
    public DateTimeOffset? DeliveryVisibleAfter { get; }

    /// <summary>Null means no recipient protocol is declared; it never authorizes recipient selection.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? StimulusDeliveryProtocolVersion { get; }

    /// <summary>Persistence scope accepted with a required-source commit, including publishers without TenantId.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PersistenceScope? StimulusDeliverySourceScope { get; }

    /// <summary>Absent until the first delivery installs the complete set; a present empty set is final.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StimulusDeliverySnapshot? RecipientSnapshot { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuntimeStandaloneIngressSource? StandaloneIngress { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SubscriptionDeliveryProtocolVersion { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuntimeSubscriptionDelivery? SubscriptionDelivery { get; }

    /// <summary>Provider-sealed ordinary start commands, keyed by deterministic target execution. Not caller admission proof.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, JsonElement>? SavedStimulusStarts { get; }

    /// <summary>Pure monotonic copy; only a provider's fenced source transition may persist a new command.</summary>
    public RuntimePostCommitOutboxItem WithSavedStimulusStart(WorkflowExecutionCommandEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (SavedStimulusStarts?.ContainsKey(envelope.WorkflowExecutionId) == true)
            throw new InvalidOperationException("A saved target's accepted command cannot be replaced.");
        var seals = SavedStimulusStarts?.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal) ?? new(StringComparer.Ordinal);
        seals.Add(envelope.WorkflowExecutionId, JsonSerializer.SerializeToElement(envelope, options: Elsa.Serialization.Core.JsonBaseline.Options));
        return new(OutboxItemId, Intent, Status, RecordedAt, AvailableAt, RetryPolicy, DeliveryAttemptCount,
            DeliveringOwnerId, DeliveryStartedAt, DeliveredAt, LastFailureMessage, Metadata, DeliveryFencingToken,
            DeliveryVisibleAfter, StimulusDeliveryProtocolVersion, StimulusDeliverySourceScope, RecipientSnapshot,
            StandaloneIngress, SubscriptionDeliveryProtocolVersion, SubscriptionDelivery, seals);
    }

    [JsonIgnore] public RuntimeDeliverySourceKind SourceKind => StandaloneIngress is null ? RuntimeDeliverySourceKind.WorkflowCheckpoint : RuntimeDeliverySourceKind.StandaloneIngress;
    [JsonIgnore] public string DeliveryKind => StandaloneIngress?.DeliveryKind ?? Intent!.Kind;
    [JsonIgnore] public string LogicalIntentId => StandaloneIngress?.LogicalIntentId ?? Intent!.IntentId;
    [JsonIgnore] public string SourceFingerprint => StandaloneIngress?.Fingerprint ?? RuntimeCheckpointCommitFingerprint.ComputeIntent(Intent!);
    [JsonIgnore] public PersistenceScope? SourceScope => StandaloneIngress?.Scope ?? StimulusDeliverySourceScope;
    [JsonIgnore] public string? WorkflowExecutionId => Intent?.WorkflowExecutionId;
    [JsonIgnore] public IReadOnlyDictionary<string, string> DeliveryMetadata => Intent?.Metadata ?? Metadata;

    public RuntimePostCommitIntent RequireWorkflowIntent() => Intent ??
        throw new InvalidOperationException("A standalone ingress source has no workflow publisher intent.");

    public static RuntimePostCommitOutboxItem CreateStandaloneIngress(RuntimeStandaloneIngressSource source,
        RuntimeSubscriptionDelivery delivery, RuntimePostCommitRetryPolicy retryPolicy)
    {
        ArgumentNullException.ThrowIfNull(source); ArgumentNullException.ThrowIfNull(delivery); ArgumentNullException.ThrowIfNull(retryPolicy);
        if (delivery.Progress.Any(item => item.Phase != RuntimeRecipientPhase.Pending))
            throw new ArgumentException("New source admission begins with pending recipients.", nameof(delivery));
        return new(source.OutboxItemId, null, RuntimePostCommitOutboxStatus.Pending, source.RecordedAt, source.RecordedAt,
            retryPolicy, 0, null, null, null, null, null, 0, null, null, null, null,
            source, RuntimeSubscriptionDelivery.CurrentVersion, delivery);
    }

    /// <summary>Providers still own the physical compare/fence and retention acceptance of this immutable transition.</summary>
    public RuntimePostCommitOutboxItem WithSubscriptionDelivery(RuntimeSubscriptionDelivery delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        if (SubscriptionDelivery is { } current && current.SelectionFingerprint != delivery.SelectionFingerprint)
            throw new InvalidOperationException("An accepted complete subscription selection cannot be replaced.");
        if (SubscriptionDelivery is { } previous)
        {
            foreach (var state in delivery.Progress) _ = previous.WithProgress(state);
            if (previous.WaitDelivery is not null)
                _ = previous.WithWaitDelivery(delivery.WaitDelivery ?? throw new InvalidOperationException("Accepted ordinary waits cannot be removed."));
        }
        if (SubscriptionDelivery?.ControlFacts is { } previousFacts)
            (delivery.ControlFacts ?? throw new InvalidOperationException("Source control facts cannot be erased.")).EnsurePreserves(previousFacts);
        return new(OutboxItemId, Intent, Status, RecordedAt, AvailableAt, RetryPolicy, DeliveryAttemptCount,
            DeliveringOwnerId, DeliveryStartedAt, DeliveredAt, LastFailureMessage, Metadata, DeliveryFencingToken,
            DeliveryVisibleAfter, StimulusDeliveryProtocolVersion, StimulusDeliverySourceScope, RecipientSnapshot,
            StandaloneIngress, SubscriptionDeliveryProtocolVersion, delivery, SavedStimulusStarts);
    }

    /// <summary>Whether unresolved stimulus delivery still needs this publisher or an exact recipient's execution/dedup state.</summary>
    /// <remarks>Every status except Delivered is owed, including FailedFinal and Cancelled. Snapshot absence retains the
    /// declared publisher; a selected start requires the original per-artifact key. Source rows themselves remain retained.</remarks>
    public bool RetainsExecutionForStimulusDelivery(string workflowExecutionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowExecutionId);
        if (Status == RuntimePostCommitOutboxStatus.Delivered) return false;
        if (SubscriptionDeliveryProtocolVersion is not null && Intent?.WorkflowExecutionId == workflowExecutionId) return true;
        if (SubscriptionDelivery?.Recipients.Any(recipient => recipient.StartIdentity.WorkflowExecutionId == workflowExecutionId &&
            SubscriptionDelivery.Progress.Single(progress => progress.RecipientId == recipient.RecipientId).Phase != RuntimeRecipientPhase.CancelledBeforeDispatch) == true) return true;
        if (SubscriptionDelivery?.WaitDelivery?.Recipients.Any(recipient => recipient.Identity.WorkflowExecutionId == workflowExecutionId) == true) return true;
        if (StimulusDeliveryProtocolVersion is null) return false;
        if (Intent!.WorkflowExecutionId == workflowExecutionId) return true;
        if (RecipientSnapshot is not { } snapshot) return false;
        if (snapshot.Resumes.Any(recipient => recipient.WorkflowExecutionId == workflowExecutionId)) return true;
        if (snapshot.Starts.Count == 0) return false;
        var key = Intent.IdempotencyKey ?? throw new InvalidDataException("A saved start cohort has no deterministic source key.");
        return snapshot.Starts.Any(recipient => KeyedWorkflowStartIdentity.For(key, recipient.Executable.ArtifactId)
            .WorkflowExecutionId == workflowExecutionId);
    }

    /// <summary>Pure absent-to-whole transition; providers must pass their current authoritative source and publisher.</summary>
    public RuntimePostCommitOutboxItem InstallRecipientSnapshot(PostCommitDeliveryContext source,
        StimulusDeliverySnapshot candidate, WorkflowExecutionState publisher, PersistenceScope scope, DateTimeOffset observedAt)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(scope);
        if (!candidate.MatchesSource(source))
            throw new ArgumentException("The proposed cohort does not match its source.", nameof(candidate));
        if (!candidate.Scope.Matches(publisher, scope))
            throw new InvalidDataException("The persisted source or authoritative publisher differs from the recipient proposal.");
        ValidateStimulusSource(source.SourceOutboxItemId, source.IntentFingerprint, source.Scope,
            source.Claim.OwnerId, source.Claim.FencingToken, publisher, scope, observedAt);
        if (RecipientSnapshot is { } winner)
        {
            if (!winner.MatchesSource(source) || !winner.Scope.Matches(publisher, scope))
                throw new InvalidDataException("The persisted recipient cohort differs from its authoritative source.");
            return this;
        }
        return new(OutboxItemId, Intent, Status, RecordedAt, AvailableAt, RetryPolicy, DeliveryAttemptCount,
            DeliveringOwnerId, DeliveryStartedAt, DeliveredAt, LastFailureMessage, Metadata, DeliveryFencingToken,
            DeliveryVisibleAfter, StimulusDeliveryProtocolVersion, StimulusDeliverySourceScope, candidate,
            StandaloneIngress, SubscriptionDeliveryProtocolVersion, SubscriptionDelivery, SavedStimulusStarts);
    }

    /// <summary>Validate a provider's canonical source and current claim before selection or saved-recipient effects.</summary>
    /// <remarks>Only providers supply authoritative physical data, publisher and time. The returned context grants no
    /// independent authority; an absent cohort permits selection, while a prior data-only cohort refuses.</remarks>
    public PostCommitDeliveryContext OpenStimulusDeliverySource(PostCommitDeliveryContext expected,
        WorkflowExecutionState publisher, PersistenceScope scope, DateTimeOffset observedAt)
    {
        ArgumentNullException.ThrowIfNull(expected); ArgumentNullException.ThrowIfNull(publisher); ArgumentNullException.ThrowIfNull(scope);
        ValidateStimulusSource(expected.SourceOutboxItemId, expected.IntentFingerprint, expected.Scope,
            expected.Claim.OwnerId, expected.Claim.FencingToken, publisher, scope, observedAt);
        if (expected.Claim.Item.RecipientSnapshot is { } observedWinner && !observedWinner.IsEquivalentTo(RecipientSnapshot))
            throw new InvalidDataException("A previously observed immutable cohort was removed or replaced.");
        var source = new PostCommitDeliveryContext(new(this, expected.Claim.OwnerId, expected.Claim.FencingToken,
            DeliveryStartedAt ?? throw new InvalidDataException("The physical source has no claim start."), DeliveryVisibleAfter!.Value), scope);
        if (RecipientSnapshot is { } snapshot &&
            (snapshot.RetentionAcceptanceVersion != StimulusDeliverySnapshot.CurrentRetentionAcceptanceVersion ||
             !snapshot.MatchesSource(source) || !snapshot.Scope.Matches(publisher, scope)))
            throw new InvalidDataException("The saved cohort has no matching verified source/publisher acceptance.");
        return source;
    }

    /// <summary>Pure validation of compact saved-start provenance against a provider's current physical source/publisher.</summary>
    /// <remarks>The returned context is not independent authorization. Providers supply scoped physical data and trusted
    /// time; reference eligibility, executable retention and recipient admission remain separate requirements.</remarks>
    public PostCommitDeliveryContext OpenSavedStartSource(WorkflowExecutableStimulusDeliveryAuthority authority,
        WorkflowExecutionState publisher, PersistenceScope scope, DateTimeOffset observedAt)
    {
        ArgumentNullException.ThrowIfNull(authority); ArgumentNullException.ThrowIfNull(publisher); ArgumentNullException.ThrowIfNull(scope);
        ValidateStimulusSource(authority.SourceOutboxItemId, authority.IntentFingerprint, authority.Scope,
            authority.OwnerId, authority.FencingToken, publisher, scope, observedAt);
        var snapshot = RecipientSnapshot ?? throw new InvalidDataException("The exact source has no accepted recipient cohort.");
        var claim = new RuntimePostCommitOutboxClaim(this, authority.OwnerId, authority.FencingToken,
            DeliveryStartedAt ?? throw new InvalidDataException("The physical source has no claim start."), DeliveryVisibleAfter!.Value);
        var source = new PostCommitDeliveryContext(claim, scope);
        if (!snapshot.MatchesSource(source) || !snapshot.Scope.Matches(publisher, scope))
            throw new InvalidDataException("The saved cohort differs from its authoritative source or publisher.");
        var recipient = snapshot.Starts.SingleOrDefault(entry => entry.Binding.TriggerBindingId == authority.TriggerBindingId);
        if (recipient is null || !recipient.SourceProvenanceCaptured)
            throw new InvalidDataException("No captured start entry authorizes the requested binding.");
        return source;
    }

    private void ValidateStimulusSource(string sourceOutboxItemId, string intentFingerprint, PersistenceScope expectedScope,
        string ownerId, long fencingToken, WorkflowExecutionState publisher, PersistenceScope scope, DateTimeOffset observedAt)
    {
        if (OutboxItemId != sourceOutboxItemId || scope != expectedScope ||
            Intent is null || RuntimeCheckpointCommitFingerprint.ComputeIntent(Intent) != intentFingerprint || publisher.WorkflowExecutionId != Intent.WorkflowExecutionId)
            throw new InvalidDataException("The persisted source or authoritative publisher differs from delivery provenance.");
        if (Status != RuntimePostCommitOutboxStatus.Delivering || DeliveringOwnerId != ownerId ||
            DeliveryFencingToken != fencingToken || DeliveryVisibleAfter is null || DeliveryVisibleAfter <= observedAt)
            throw new RuntimePostCommitOutboxStaleClaimException(OutboxItemId, ownerId, fencingToken,
                DeliveringOwnerId, DeliveryFencingToken, Status);
        if (StimulusDeliverySourceScope != scope || StimulusDeliveryProtocolVersion != StimulusDeliverySnapshot.CurrentVersion)
            throw new InvalidDataException("Legacy delivery responsibility requires recovery; recipients cannot be reconstructed.");
    }

    public bool IsTerminal => Status is RuntimePostCommitOutboxStatus.Delivered
        or RuntimePostCommitOutboxStatus.FailedFinal
        or RuntimePostCommitOutboxStatus.Cancelled;

    /// <summary>Whether <paramref name="other"/> is the same item in the same delivery state, field for field.</summary>
    public bool IsEquivalentTo(RuntimePostCommitOutboxItem? other) =>
        other is not null &&
        StringComparer.Ordinal.Equals(OutboxItemId, other.OutboxItemId) &&
        (Intent is null ? other.Intent is null : Intent.IsEquivalentTo(other.Intent)) &&
        Status == other.Status &&
        RecordedAt == other.RecordedAt &&
        AvailableAt == other.AvailableAt &&
        RetryPolicy.IsEquivalentTo(other.RetryPolicy) &&
        DeliveryAttemptCount == other.DeliveryAttemptCount &&
        StringComparer.Ordinal.Equals(DeliveringOwnerId, other.DeliveringOwnerId) &&
        DeliveryStartedAt == other.DeliveryStartedAt &&
        DeliveredAt == other.DeliveredAt &&
        StringComparer.Ordinal.Equals(LastFailureMessage, other.LastFailureMessage) &&
        RuntimeModelMetadata.AreEqual(Metadata, other.Metadata) &&
        DeliveryFencingToken == other.DeliveryFencingToken &&
        DeliveryVisibleAfter == other.DeliveryVisibleAfter &&
        StimulusDeliveryProtocolVersion == other.StimulusDeliveryProtocolVersion &&
        StimulusDeliverySourceScope == other.StimulusDeliverySourceScope &&
        (RecipientSnapshot is null ? other.RecipientSnapshot is null : RecipientSnapshot.IsEquivalentTo(other.RecipientSnapshot)) &&
        (StandaloneIngress is null ? other.StandaloneIngress is null : StandaloneIngress.IsEquivalentTo(other.StandaloneIngress)) &&
        SubscriptionDeliveryProtocolVersion == other.SubscriptionDeliveryProtocolVersion &&
        ((SavedStimulusStarts is null && other.SavedStimulusStarts is null) ||
         (SavedStimulusStarts is not null && other.SavedStimulusStarts is not null && SavedStimulusStarts.Count == other.SavedStimulusStarts.Count &&
          SavedStimulusStarts.All(pair => other.SavedStimulusStarts.TryGetValue(pair.Key, out var value) && Elsa.Serialization.Core.JsonCanonicalForm.Equals(pair.Value, value)))) &&
        (SubscriptionDelivery is null ? other.SubscriptionDelivery is null : SubscriptionDelivery.IsEquivalentTo(other.SubscriptionDelivery));

    /// <summary>
    /// Exact-replay idempotency for saving a pending item whose identity already exists: the save is a replay only when both
    /// items are pending and equivalent in every field. Anything else is a conflict, never a silent overwrite.
    /// </summary>
    /// <remarks>
    /// This answers "is this the same pending item again?". It fits a checkpoint outbox, whose item identity includes the
    /// commit identity, so a legitimate repeat is an exact replay. It is deliberately not the rule for re-asserting a
    /// responsibility that other writers may already be delivering; use <see cref="CarriesResponsibilityFor"/> for that.
    /// </remarks>
    public bool IsEquivalentPendingItem(RuntimePostCommitOutboxItem? other) =>
        Status == RuntimePostCommitOutboxStatus.Pending &&
        other is { Status: RuntimePostCommitOutboxStatus.Pending } &&
        IsEquivalentTo(other);

    /// <summary>
    /// Whether this item already carries the logical responsibility <paramref name="intent"/> describes, whatever its
    /// delivery progress. A writer re-asserting that responsibility must then keep this item exactly as it is: writing it
    /// back as pending would regress a claimed or delivered item and could deliver the same work twice.
    /// </summary>
    /// <remarks>
    /// This answers "is this the same responsibility?", not "is this the same pending item?". Test-scope cleanup needs it:
    /// concurrent and repeated cleanups must converge, and between two cleaners the cancellation item may
    /// already have been claimed, delivered, or retried. Do not replace it with <see cref="IsEquivalentPendingItem"/>.
    /// </remarks>
    public bool CarriesResponsibilityFor(RuntimePostCommitIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        return Intent?.IsEquivalentTo(intent) == true;
    }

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

            // Token zero with no visibility is accepted only as the legacy v1 Delivering representation. Every v2
            // claim created through the claim contract carries both a positive token and visibility deadline.
            if ((deliveryFencingToken > 0) != (deliveryVisibleAfter is not null))
                throw new ArgumentException("A claimed outbox item requires both a positive fencing token and visibility deadline.", nameof(deliveryFencingToken));
            if (deliveryVisibleAfter is { } visibleAfter && visibleAfter <= deliveryStartedAt)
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

public sealed class RuntimePostCommitOutboxClaimRequest
{
    public RuntimePostCommitOutboxClaimRequest(
        string ownerId,
        DateTimeOffset now,
        TimeSpan visibilityTimeout,
        int limit,
        string? workflowExecutionId = null,
        string? intentKind = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        if (visibilityTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(visibilityTimeout), "Outbox claim visibility timeout must be greater than zero.");
        if (limit <= 0)
            throw new ArgumentOutOfRangeException(nameof(limit), "Outbox claim limit must be greater than zero.");
        ValidateOptional(workflowExecutionId, nameof(workflowExecutionId));
        if (intentKind is not null)
            RuntimePostCommitIntent.ValidateKind(intentKind, nameof(intentKind));

        OwnerId = ownerId;
        Now = now;
        VisibilityTimeout = visibilityTimeout;
        Limit = limit;
        WorkflowExecutionId = workflowExecutionId;
        IntentKind = intentKind;
    }

    public string OwnerId { get; }
    public DateTimeOffset Now { get; }
    public TimeSpan VisibilityTimeout { get; }
    public int Limit { get; }
    public string? WorkflowExecutionId { get; }
    public string? IntentKind { get; }

    private static void ValidateOptional(string? value, string parameterName)
    {
        if (value is not null && string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Outbox claim filters cannot be blank.", parameterName);
    }
}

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

/// <summary>One fenced outbox completion plus its optional atomic dispatch lifecycle projection.</summary>
public sealed class RuntimePostCommitOutboxClaimCompletion
{
    public RuntimePostCommitOutboxClaimCompletion(
        RuntimePostCommitOutboxClaim claim,
        RuntimePostCommitOutboxDeliveryResult deliveryResult,
        WorkflowDispatchRecord? workflowDispatch = null,
        RuntimePostCommitOutboxItem? followUpOutboxItem = null)
    {
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(deliveryResult);
        if (!StringComparer.Ordinal.Equals(claim.OutboxItemId, deliveryResult.OutboxItemId))
            throw new ArgumentException("The outbox delivery result must identify the claimed item.", nameof(deliveryResult));
        if (workflowDispatch is not null)
        {
            var becomesFinal = deliveryResult.Status == RuntimePostCommitOutboxStatus.FailedFinal ||
                deliveryResult.Status == RuntimePostCommitOutboxStatus.FailedRetryable &&
                claim.Item.RetryPolicy.IsExhaustedAfterAttempt(
                    RuntimePostCommitRetryPolicy.SaturatingIncrement(claim.Item.DeliveryAttemptCount));
            if (!becomesFinal ||
                workflowDispatch.Status != WorkflowDispatchStatus.DispatchFailed)
            {
                throw new ArgumentException("An outbox claim failure projection requires a failed delivery result and DispatchFailed status.", nameof(workflowDispatch));
            }

            var identity = new WorkflowDispatchIdentity(
                workflowDispatch.ParentWorkflowExecutionId,
                workflowDispatch.ParentActivityExecutionId);
            var authorized = claim.Item.Intent is not null && StringComparer.Ordinal.Equals(claim.Item.Intent.Kind, WorkflowDispatchLifecycle.StartChildIntentKind) &&
                StringComparer.Ordinal.Equals(claim.Item.Intent.WorkflowExecutionId, workflowDispatch.ParentWorkflowExecutionId) &&
                StringComparer.Ordinal.Equals(claim.Item.Intent.ActivityExecutionId, workflowDispatch.ParentActivityExecutionId) &&
                StringComparer.Ordinal.Equals(claim.Item.Intent.IntentId, identity.StartIntentId) &&
                StringComparer.Ordinal.Equals(claim.Item.Intent.IdempotencyKey, identity.StartIdempotencyKey) &&
                claim.Item.Intent.Metadata.TryGetValue(RuntimeMetadataKeys.DispatchId, out var dispatchId) &&
                StringComparer.Ordinal.Equals(dispatchId, workflowDispatch.DispatchId) &&
                StringComparer.Ordinal.Equals(workflowDispatch.DispatchId, identity.DispatchId) &&
                WorkflowDispatchLifecycle.ReadSafeDiagnosticCode(workflowDispatch) is not null &&
                WorkflowDispatchLifecycle.ReadSafeDiagnosticCategory(workflowDispatch) is not null;
            if (!authorized)
                throw new ArgumentException("The claimed outbox intent does not authorize this workflow-dispatch failure projection.", nameof(workflowDispatch));
        }
        if (followUpOutboxItem is not null)
        {
            if (followUpOutboxItem.RecipientSnapshot?.RetentionAcceptanceVersion is not null)
                throw new ArgumentException("A failure follow-up cannot mint a verified cohort acceptance witness.", nameof(followUpOutboxItem));
            if (workflowDispatch is null || workflowDispatch.Mode != WorkflowDispatchMode.WaitForCompletion)
                throw new ArgumentException("A failure follow-up is valid only for a waited workflow dispatch.", nameof(followUpOutboxItem));
            var identity = new WorkflowDispatchIdentity(
                workflowDispatch.ParentWorkflowExecutionId,
                workflowDispatch.ParentActivityExecutionId);
            var generation = WorkflowDispatchLifecycle.ReadDeliveryGeneration(workflowDispatch);
            var authorized = followUpOutboxItem.Intent is not null && followUpOutboxItem.Status == RuntimePostCommitOutboxStatus.Pending &&
                StringComparer.Ordinal.Equals(followUpOutboxItem.Intent.Kind, WorkflowDispatchLifecycle.ResumeParentIntentKind) &&
                followUpOutboxItem.DeliveryAttemptCount == 0 &&
                followUpOutboxItem.DeliveringOwnerId is null &&
                followUpOutboxItem.DeliveryStartedAt is null &&
                followUpOutboxItem.DeliveredAt is null &&
                followUpOutboxItem.LastFailureMessage is null &&
                followUpOutboxItem.RetryPolicy.RetryUntilAcknowledged &&
                StringComparer.Ordinal.Equals(followUpOutboxItem.OutboxItemId, identity.WaitFailureResumeOutboxItemId(generation)) &&
                StringComparer.Ordinal.Equals(followUpOutboxItem.Intent.IntentId, identity.ParentResumeIntentId) &&
                StringComparer.Ordinal.Equals(followUpOutboxItem.Intent.IdempotencyKey, identity.ParentResumeIdempotencyKey) &&
                StringComparer.Ordinal.Equals(followUpOutboxItem.Intent.WorkflowExecutionId, workflowDispatch.ParentWorkflowExecutionId) &&
                StringComparer.Ordinal.Equals(followUpOutboxItem.Intent.ActivityExecutionId, workflowDispatch.ParentActivityExecutionId) &&
                followUpOutboxItem.Intent.RecordedAt == deliveryResult.RecordedAt &&
                followUpOutboxItem.RecordedAt == deliveryResult.RecordedAt &&
                followUpOutboxItem.AvailableAt == deliveryResult.RecordedAt &&
                followUpOutboxItem.Intent.Metadata.TryGetValue(RuntimeMetadataKeys.DispatchId, out var followUpDispatchId) &&
                StringComparer.Ordinal.Equals(followUpDispatchId, workflowDispatch.DispatchId) &&
                followUpOutboxItem.Intent.Metadata.TryGetValue(RuntimeMetadataKeys.ChildWorkflowExecutionId, out var childWorkflowExecutionId) &&
                StringComparer.Ordinal.Equals(childWorkflowExecutionId, workflowDispatch.ChildWorkflowExecutionId);
            if (!authorized)
                throw new ArgumentException("The failure follow-up does not match the waited dispatch and deterministic parent-resume identity.", nameof(followUpOutboxItem));
        }

        Claim = claim;
        DeliveryResult = deliveryResult;
        WorkflowDispatch = workflowDispatch;
        FollowUpOutboxItem = followUpOutboxItem;
    }

    public RuntimePostCommitOutboxClaim Claim { get; }
    public RuntimePostCommitOutboxDeliveryResult DeliveryResult { get; }
    public WorkflowDispatchRecord? WorkflowDispatch { get; }
    public RuntimePostCommitOutboxItem? FollowUpOutboxItem { get; }
}

/// <summary>Which outcome a <see cref="RuntimePostCommitOutboxClaimCompletion"/> actually persisted.</summary>
public enum RuntimePostCommitOutboxClaimCompletionOutcome
{
    /// <summary>The delivery result was persisted as presented, with the dispatch projection and follow-up it carried.</summary>
    Persisted,

    /// <summary>
    /// A final child-start failure found durable evidence that the child exists
    /// (<see cref="WorkflowDispatchLifecycle.ResolveSuccessfulChildDelivery"/>), so the start was persisted as delivered and
    /// the dispatch projection and follow-up it carried were discarded.
    /// </summary>
    DeliveredOnChildEvidence,

    /// <summary>
    /// Another deliverer owns this item — it is <see cref="RuntimePostCommitOutboxStatus.Delivering"/> under a different
    /// owner, or it carries a positive fencing token the claim-less caller does not hold. The retained fence remains
    /// foreign after its owner completes the item, so this outcome also applies when that completion made the item
    /// terminal. NOTHING was written: status, owner, fencing token, attempt count, failure message and availability are
    /// all untouched.
    ///
    /// <para>Contention is legitimate rather than exceptional. A live drain skips the durable claim round-trip while the
    /// resumption sweep claims across every execution with no filter, so the two can hold the same item; this outcome is
    /// how the losing deliverer reports that without failing its caller. A superseded nonterminal item remains a crash
    /// backstop — claim expiry and the resumption sweep still redeliver it idempotently. An item already completed by its
    /// fenced owner stays terminal.</para>
    /// </summary>
    SupersededByOtherOwner
}

/// <summary>
/// What one <see cref="RuntimePostCommitOutboxClaimCompletion"/> persists, decided by
/// <see cref="RuntimePostCommitOutboxClaimTransitions.ResolveCompletion"/>: the completed claimed item, the dispatch record and
/// follow-up item to write, if any, and the outcome to report.
/// </summary>
public sealed record RuntimePostCommitOutboxClaimCompletionResolution(
    RuntimePostCommitOutboxItem OutboxItem,
    WorkflowDispatchRecord? WorkflowDispatch,
    RuntimePostCommitOutboxItem? FollowUpOutboxItem,
    RuntimePostCommitOutboxClaimCompletionOutcome Outcome);

/// <summary>Provider-neutral DispatchWorkflow final-failure projection produced before fenced completion.</summary>
public sealed class PostCommitFailureProjection
{
    public PostCommitFailureProjection(
        WorkflowDispatchRecord workflowDispatch,
        RuntimePostCommitOutboxItem? followUpOutboxItem = null)
    {
        ArgumentNullException.ThrowIfNull(workflowDispatch);
        if (workflowDispatch.Status != WorkflowDispatchStatus.DispatchFailed)
            throw new ArgumentException("A delivery-failure projection requires DispatchFailed lifecycle state.", nameof(workflowDispatch));
        if (followUpOutboxItem is not null && workflowDispatch.Mode != WorkflowDispatchMode.WaitForCompletion)
            throw new ArgumentException("Only a waited dispatch can carry a delivery-failure follow-up.", nameof(followUpOutboxItem));

        WorkflowDispatch = workflowDispatch;
        FollowUpOutboxItem = followUpOutboxItem;
    }

    public WorkflowDispatchRecord WorkflowDispatch { get; }
    public RuntimePostCommitOutboxItem? FollowUpOutboxItem { get; }
}

/// <summary>Shared claim and completion transitions for in-memory and durable outbox stores.</summary>
public static class RuntimePostCommitOutboxClaimTransitions
{
    public const string FirstDeliveryAttemptedAtMetadataKey = "runtime.delivery.firstAttemptedAt";

    public static DateTimeOffset ClaimableAt(RuntimePostCommitOutboxItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Status == RuntimePostCommitOutboxStatus.Delivering
            ? item.DeliveryVisibleAfter ?? DateTimeOffset.MaxValue
            : item.AvailableAt ?? DateTimeOffset.MinValue;
    }

    public static DateTimeOffset? ReadFirstDeliveryAttemptedAt(RuntimePostCommitOutboxItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Metadata.TryGetValue(FirstDeliveryAttemptedAtMetadataKey, out var value) &&
               DateTimeOffset.TryParseExact(value, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var attemptedAt)
            ? attemptedAt
            : null;
    }

    public static bool CanClaim(RuntimePostCommitOutboxItem item, RuntimePostCommitOutboxClaimRequest request)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(request);

        if (request.WorkflowExecutionId is not null &&
            !StringComparer.Ordinal.Equals(item.WorkflowExecutionId, request.WorkflowExecutionId))
            return false;
        if (request.IntentKind is not null && !StringComparer.Ordinal.Equals(item.DeliveryKind, request.IntentKind))
            return false;
        if (item.Status == RuntimePostCommitOutboxStatus.Delivering)
            return item.DeliveryVisibleAfter is { } visibleAfter && visibleAfter <= request.Now;
        if (item.AvailableAt is { } availableAt && availableAt > request.Now)
            return false;
        if (item.Status == RuntimePostCommitOutboxStatus.Pending)
            return true;
        return item.Status == RuntimePostCommitOutboxStatus.FailedRetryable &&
               !item.RetryPolicy.IsExhaustedAfterAttempt(item.DeliveryAttemptCount);
    }

    public static RuntimePostCommitOutboxClaim Claim(
        RuntimePostCommitOutboxItem item,
        RuntimePostCommitOutboxClaimRequest request)
    {
        if (!CanClaim(item, request))
            throw new InvalidOperationException($"Post-commit outbox item '{item.OutboxItemId}' is not claimable.");

        var token = checked(item.DeliveryFencingToken + 1);
        var visibleAfter = request.Now.Add(request.VisibilityTimeout);
        var metadata = item.Metadata.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        metadata.TryAdd(FirstDeliveryAttemptedAtMetadataKey, request.Now.ToString("O", CultureInfo.InvariantCulture));
        var claimedItem = Copy(
            item,
            RuntimePostCommitOutboxStatus.Delivering,
            item.AvailableAt,
            item.DeliveryAttemptCount,
            request.OwnerId,
            request.Now,
            deliveredAt: null,
            item.LastFailureMessage,
            token,
            visibleAfter,
            metadata);
        return new RuntimePostCommitOutboxClaim(claimedItem, request.OwnerId, token, request.Now, visibleAfter);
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
        var renewedItem = Copy(
            current,
            RuntimePostCommitOutboxStatus.Delivering,
            current.AvailableAt,
            current.DeliveryAttemptCount,
            current.DeliveringOwnerId,
            current.DeliveryStartedAt,
            deliveredAt: null,
            current.LastFailureMessage,
            current.DeliveryFencingToken,
            visibleAfter,
            current.Metadata);
        return new RuntimePostCommitOutboxClaim(renewedItem, claim.OwnerId, claim.FencingToken, claim.ClaimedAt, visibleAfter);
    }

    private static bool IsHeldBy(RuntimePostCommitOutboxItem current, RuntimePostCommitOutboxClaim claim) =>
        current.Status == RuntimePostCommitOutboxStatus.Delivering &&
        StringComparer.Ordinal.Equals(current.DeliveringOwnerId, claim.OwnerId) &&
        current.DeliveryFencingToken == claim.FencingToken;

    public static RuntimePostCommitOutboxItem Complete(
        RuntimePostCommitOutboxItem current,
        RuntimePostCommitOutboxClaim claim,
        RuntimePostCommitOutboxDeliveryResult result)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(result);

        if (!StringComparer.Ordinal.Equals(current.OutboxItemId, claim.OutboxItemId) ||
            !StringComparer.Ordinal.Equals(result.OutboxItemId, claim.OutboxItemId))
        {
            throw new InvalidOperationException($"Post-commit outbox completion identity does not match claim '{claim.OutboxItemId}'.");
        }

        if (!IsHeldBy(current, claim))
        {
            throw new RuntimePostCommitOutboxStaleClaimException(
                claim.OutboxItemId,
                claim.OwnerId,
                claim.FencingToken,
                current.DeliveringOwnerId,
                current.DeliveryFencingToken,
                current.Status);
        }

        var attemptCount = RuntimePostCommitRetryPolicy.SaturatingIncrement(current.DeliveryAttemptCount);
        var status = result.Status == RuntimePostCommitOutboxStatus.FailedRetryable &&
                     current.RetryPolicy.IsExhaustedAfterAttempt(attemptCount)
            ? RuntimePostCommitOutboxStatus.FailedFinal
            : result.Status;
        DateTimeOffset? availableAt = status == RuntimePostCommitOutboxStatus.FailedRetryable
            ? result.RecordedAt.Add(current.RetryPolicy.Delay ?? TimeSpan.Zero)
            : null;
        return Copy(
            current,
            status,
            availableAt,
            attemptCount,
            deliveringOwnerId: null,
            deliveryStartedAt: null,
            deliveredAt: status == RuntimePostCommitOutboxStatus.Delivered ? result.RecordedAt : null,
            result.FailureMessage,
            current.DeliveryFencingToken,
            deliveryVisibleAfter: null,
            current.Metadata);
    }

    /// <summary>
    /// Decides what completing <paramref name="completion"/> persists. Every claim-completion store, and a coalescing session
    /// that owns the claim, calls this inside its own atomic boundary with the claimed item it holds and, when the completion
    /// projects a dispatch failure, the dispatch it holds and the child execution state it reads. Durable evidence that the
    /// child exists outranks a final start failure (<see cref="WorkflowDispatchLifecycle.ResolveSuccessfulChildDelivery"/>):
    /// the start is persisted as delivered, and the projection and its follow-up are discarded.
    /// </summary>
    public static RuntimePostCommitOutboxClaimCompletionResolution ResolveCompletion(
        RuntimePostCommitOutboxClaimCompletion completion,
        RuntimePostCommitOutboxItem current,
        WorkflowDispatchRecord? currentDispatch,
        WorkflowExecutionState? childExecution)
    {
        ArgumentNullException.ThrowIfNull(completion);
        ArgumentNullException.ThrowIfNull(current);

        // Validate the claim and its fence before lifecycle precedence. A stale claimant cannot turn a newer generation into
        // an acknowledgement merely because the deterministic child is now visible.
        var completed = Complete(current, completion.Claim, completion.DeliveryResult);
        if (completion.WorkflowDispatch is not { } projectedDispatch)
            return new(completed, null, null, RuntimePostCommitOutboxClaimCompletionOutcome.Persisted);
        if (currentDispatch is null || !StringComparer.Ordinal.Equals(currentDispatch.DispatchId, projectedDispatch.DispatchId))
            throw new InvalidOperationException($"Workflow dispatch '{projectedDispatch.DispatchId}' is required to complete its claimed start.");

        if (WorkflowDispatchLifecycle.ResolveSuccessfulChildDelivery(
                currentDispatch,
                childExecution,
                completion.DeliveryResult.RecordedAt) is { } childEvidence)
        {
            var delivered = Complete(
                current,
                completion.Claim,
                new RuntimePostCommitOutboxDeliveryResult(
                    completion.Claim.OutboxItemId,
                    RuntimePostCommitOutboxStatus.Delivered,
                    completion.DeliveryResult.RecordedAt));
            return new(delivered, childEvidence, null, RuntimePostCommitOutboxClaimCompletionOutcome.DeliveredOnChildEvidence);
        }

        WorkflowDispatchLifecycle.ValidateTransition(currentDispatch, projectedDispatch);
        if (completed.Status != RuntimePostCommitOutboxStatus.FailedFinal ||
            projectedDispatch.Status != WorkflowDispatchStatus.DispatchFailed)
        {
            throw new InvalidOperationException(
                "An atomic workflow-dispatch projection is valid only for a final outbox failure and DispatchFailed lifecycle state.");
        }
        if (completion.FollowUpOutboxItem is { } followUp &&
            StringComparer.Ordinal.Equals(followUp.OutboxItemId, completion.Claim.OutboxItemId))
        {
            throw new InvalidOperationException("A post-commit follow-up cannot replace the claimed outbox item.");
        }

        return new(completed, projectedDispatch, completion.FollowUpOutboxItem, RuntimePostCommitOutboxClaimCompletionOutcome.Persisted);
    }

    /// <summary>Reopens the same terminal delivery responsibility while advancing its fence.</summary>
    public static RuntimePostCommitOutboxItem RedriveFailedFinal(
        RuntimePostCommitOutboxItem item,
        DateTimeOffset availableAt)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (availableAt == default)
            throw new ArgumentOutOfRangeException(nameof(availableAt), "A post-commit redrive requires a recorded availability time.");
        if (item.Status != RuntimePostCommitOutboxStatus.FailedFinal)
            throw new InvalidOperationException($"Post-commit outbox item '{item.OutboxItemId}' is not a failed-final dead letter.");

        var metadata = item.Metadata
            .Where(entry => !StringComparer.Ordinal.Equals(entry.Key, FirstDeliveryAttemptedAtMetadataKey))
            .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        return Copy(
            item,
            RuntimePostCommitOutboxStatus.Pending,
            availableAt,
            deliveryAttemptCount: 0,
            deliveringOwnerId: null,
            deliveryStartedAt: null,
            deliveredAt: null,
            lastFailureMessage: null,
            deliveryFencingToken: checked(item.DeliveryFencingToken + 1),
            deliveryVisibleAfter: null,
            metadata);
    }

    private static RuntimePostCommitOutboxItem Copy(
        RuntimePostCommitOutboxItem item,
        RuntimePostCommitOutboxStatus status,
        DateTimeOffset? availableAt,
        int deliveryAttemptCount,
        string? deliveringOwnerId,
        DateTimeOffset? deliveryStartedAt,
        DateTimeOffset? deliveredAt,
        string? lastFailureMessage,
        long deliveryFencingToken,
        DateTimeOffset? deliveryVisibleAfter,
        IReadOnlyDictionary<string, string> metadata) =>
        new(
            item.OutboxItemId,
            item.Intent,
            status,
            item.RecordedAt,
            availableAt,
            item.RetryPolicy,
            deliveryAttemptCount,
            deliveringOwnerId,
            deliveryStartedAt,
            deliveredAt,
            lastFailureMessage,
            metadata,
            deliveryFencingToken,
            deliveryVisibleAfter,
            item.StimulusDeliveryProtocolVersion,
            item.StimulusDeliverySourceScope,
            item.RecipientSnapshot,
            item.StandaloneIngress,
            item.SubscriptionDeliveryProtocolVersion,
            item.SubscriptionDelivery, item.SavedStimulusStarts);
}

public sealed class RuntimePostCommitRetryPolicy
{
    public RuntimePostCommitRetryPolicy(
        int maxAttempts,
        TimeSpan? delay,
        IReadOnlyDictionary<string, string>? metadata = null)
        : this(maxAttempts, delay, retryUntilAcknowledged: false, metadata)
    {
    }

    [JsonConstructor]
    public RuntimePostCommitRetryPolicy(
        int maxAttempts,
        TimeSpan? delay,
        bool retryUntilAcknowledged,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        if (maxAttempts < 0)
            throw new ArgumentOutOfRangeException(nameof(maxAttempts), "Maximum delivery attempts cannot be negative.");

        if (retryUntilAcknowledged && maxAttempts != 0)
            throw new ArgumentException("A retry-until-acknowledged policy cannot carry a finite maximum attempt count.", nameof(maxAttempts));

        if (!retryUntilAcknowledged && maxAttempts == 0 && delay is not null)
            throw new ArgumentException("A retry policy with no attempts cannot carry a retry delay.", nameof(delay));

        if ((maxAttempts > 0 || retryUntilAcknowledged) && delay is null)
            throw new ArgumentException("A retry policy with attempts requires a retry delay.", nameof(delay));

        if (delay <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(delay), "Retry delay must be greater than zero.");

        MaxAttempts = maxAttempts;
        Delay = delay;
        RetryUntilAcknowledged = retryUntilAcknowledged;
        Metadata = RuntimeModelMetadata.Snapshot(metadata);
    }

    public static RuntimePostCommitRetryPolicy None { get; } = new(0, null);

    public static RuntimePostCommitRetryPolicy UntilAcknowledged(
        TimeSpan delay,
        IReadOnlyDictionary<string, string>? metadata = null) =>
        new(0, delay, retryUntilAcknowledged: true, metadata: metadata);

    public int MaxAttempts { get; }
    public TimeSpan? Delay { get; }
    public bool RetryUntilAcknowledged { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }

    public bool IsExhaustedAfterAttempt(int attemptCount)
    {
        if (attemptCount < 0)
            throw new ArgumentOutOfRangeException(nameof(attemptCount));

        return !RetryUntilAcknowledged && attemptCount >= MaxAttempts;
    }

    public bool IsEquivalentTo(RuntimePostCommitRetryPolicy? other) =>
        other is not null &&
        MaxAttempts == other.MaxAttempts &&
        Delay == other.Delay &&
        RetryUntilAcknowledged == other.RetryUntilAcknowledged &&
        Metadata.Count == other.Metadata.Count &&
        Metadata.All(pair => other.Metadata.TryGetValue(pair.Key, out var value) && StringComparer.Ordinal.Equals(pair.Value, value));

    public static int SaturatingIncrement(int attemptCount)
    {
        if (attemptCount < 0)
            throw new ArgumentOutOfRangeException(nameof(attemptCount));

        return attemptCount == int.MaxValue ? int.MaxValue : attemptCount + 1;
    }
}

public sealed class RuntimePostCommitOutboxQuery
{
    public RuntimePostCommitOutboxQuery(
        DateTimeOffset now,
        int limit,
        string? workflowExecutionId = null,
        string? intentKind = null)
    {
        if (limit <= 0)
            throw new ArgumentOutOfRangeException(nameof(limit), "Outbox query limit must be greater than zero.");

        if (workflowExecutionId is not null && string.IsNullOrWhiteSpace(workflowExecutionId))
            throw new ArgumentException("Outbox workflow execution filter cannot be blank.", nameof(workflowExecutionId));

        if (intentKind is not null)
            RuntimePostCommitIntent.ValidateKind(intentKind, nameof(intentKind));

        Now = now;
        Limit = limit;
        WorkflowExecutionId = workflowExecutionId;
        IntentKind = intentKind;
    }

    public DateTimeOffset Now { get; }
    public int Limit { get; }
    public string? WorkflowExecutionId { get; }
    public string? IntentKind { get; }
}

/// <summary>
/// Selects the items <see cref="Contracts.IRuntimePostCommitOutboxClaimStore.ListClaimedAsync"/> returns: one workflow
/// execution's items of one intent kind whose delivery a deliverer took on and has not settled. That is an item claimed
/// for delivery (<see cref="RuntimePostCommitOutboxStatus.Delivering"/>) or one whose attempt failed and waits for a retry
/// (<see cref="RuntimePostCommitOutboxStatus.FailedRetryable"/>). Both filters are required, so the read stays within one
/// execution. With <see cref="DeliveredByClaimSince"/> it also selects the items a claim delivered at or after that time.
/// </summary>
public sealed class RuntimePostCommitOutboxClaimedQuery
{
    public RuntimePostCommitOutboxClaimedQuery(
        string workflowExecutionId,
        string intentKind,
        int limit,
        DateTimeOffset? deliveredByClaimSince = null)
        : this(workflowExecutionId, intentKind, limit, deliveredByClaimSince, [])
    {
    }

    public RuntimePostCommitOutboxClaimedQuery(
        string workflowExecutionId,
        string intentKind,
        int limit,
        DateTimeOffset? deliveredByClaimSince,
        IReadOnlyCollection<string> excludedDeliveredOutboxItemIds)
    {
        ArgumentNullException.ThrowIfNull(excludedDeliveredOutboxItemIds);
        var excluded = excludedDeliveredOutboxItemIds.ToFrozenSet(StringComparer.Ordinal);
        foreach (var id in excluded)
            ArgumentException.ThrowIfNullOrWhiteSpace(id, nameof(excludedDeliveredOutboxItemIds));
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowExecutionId);
        RuntimePostCommitIntent.ValidateKind(intentKind, nameof(intentKind));
        if (limit <= 0)
            throw new ArgumentOutOfRangeException(nameof(limit), "Outbox query limit must be greater than zero.");

        WorkflowExecutionId = workflowExecutionId;
        IntentKind = intentKind;
        Limit = limit;
        DeliveredByClaimSince = deliveredByClaimSince;
        ExcludedDeliveredOutboxItemIds = excluded;
    }

    public string WorkflowExecutionId { get; }
    public string IntentKind { get; }
    public int Limit { get; }

    /// <summary>
    /// When set, the listing also returns the items a claim delivered at or after this time: delivered under a fencing
    /// token (<see cref="RuntimePostCommitOutboxItem.DeliveryFencingToken"/> above zero), with
    /// <see cref="RuntimePostCommitOutboxItem.DeliveredAt"/> no earlier than it. A claim-free delivery, which a drain that
    /// owns or owned the execution makes, is never returned (#3661).
    /// </summary>
    public DateTimeOffset? DeliveredByClaimSince { get; }

    /// <summary>Previously observed delivered IDs to exclude before applying the limit. Held items remain listed.
    /// The input is copied using ordinal identity comparison.</summary>
    public IReadOnlySet<string> ExcludedDeliveredOutboxItemIds { get; }


    /// <summary>Whether <paramref name="item"/> is one this query lists.</summary>
    public bool Matches(RuntimePostCommitOutboxItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return (item.Status is RuntimePostCommitOutboxStatus.Delivering or RuntimePostCommitOutboxStatus.FailedRetryable ||
                IsDeliveredByClaimSince(item)) &&
               StringComparer.Ordinal.Equals(item.WorkflowExecutionId, WorkflowExecutionId) &&
               StringComparer.Ordinal.Equals(item.DeliveryKind, IntentKind);
    }

    private bool IsDeliveredByClaimSince(RuntimePostCommitOutboxItem item) =>
        DeliveredByClaimSince is { } since &&
        item.Status == RuntimePostCommitOutboxStatus.Delivered &&
        item.DeliveryFencingToken > 0 &&
        item.DeliveredAt >= since &&
        !ExcludedDeliveredOutboxItemIds.Contains(item.OutboxItemId);
}

public sealed class RuntimePostCommitOutboxDeliveryResult
{
    public RuntimePostCommitOutboxDeliveryResult(
        string outboxItemId,
        RuntimePostCommitOutboxStatus status,
        DateTimeOffset recordedAt,
        string? failureMessage = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outboxItemId);

        if (status is RuntimePostCommitOutboxStatus.Pending or RuntimePostCommitOutboxStatus.Delivering)
            throw new ArgumentException("Outbox delivery results must record a completed delivery outcome.", nameof(status));

        if (status is RuntimePostCommitOutboxStatus.FailedRetryable or RuntimePostCommitOutboxStatus.FailedFinal)
            ArgumentException.ThrowIfNullOrWhiteSpace(failureMessage);

        if (status is not (RuntimePostCommitOutboxStatus.FailedRetryable or RuntimePostCommitOutboxStatus.FailedFinal) && failureMessage is not null)
            throw new ArgumentException("Only failed outbox delivery results can carry a failure message.", nameof(failureMessage));

        OutboxItemId = outboxItemId;
        Status = status;
        RecordedAt = recordedAt;
        FailureMessage = failureMessage;
    }

    public string OutboxItemId { get; }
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
