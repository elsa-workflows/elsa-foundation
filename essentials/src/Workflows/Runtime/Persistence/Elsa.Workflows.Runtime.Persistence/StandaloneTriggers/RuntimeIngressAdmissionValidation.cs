using System.Text.Json;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;

namespace Elsa.Workflows.Runtime.Services.Triggers;

internal static class RuntimeIngressAdmissionValidation
{
    internal static void CheckScope(IPersistenceAccessContextAccessor access, TriggerScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        access.Current.RequireScope(); access.Current.EnsureScope(scope.Persistence);
    }

    internal static RuntimeIngressAdmissionReceipt Replay(RuntimePostCommitOutboxItem item, TriggerScope scope, string id, string fingerprint)
    {
        CheckSource(item, scope);
        if (item.OutboxItemId != id || item.StandaloneIngress.RequestFingerprint != fingerprint)
            throw new TriggerOperationException("conflict", "The source key already names different submitted content.");
        return new(item, true);
    }

    internal static void CheckSource(RuntimePostCommitOutboxItem item, TriggerScope scope)
    {
        if (item.StandaloneIngress.Scope != scope.Persistence || item.StandaloneIngress.TenantId != scope.TenantId)
            throw new InvalidDataException("The accepted ingress source differs from its exact trusted scope.");
    }

    // A read under a claim or a command already names its persistence scope; the tenant then is the source's own.
    private static void CheckSource(RuntimePostCommitOutboxItem item, PersistenceScope scope) =>
        CheckSource(item, new TriggerScope(scope, item.StandaloneIngress.TenantId));

    internal static void CheckCandidate(RuntimeIngressAdmissionRequest request, bool allowEmpty = false)
    {
        ArgumentNullException.ThrowIfNull(request); ArgumentNullException.ThrowIfNull(request.Candidate);
        ArgumentNullException.ThrowIfNull(request.Targets);
        CheckSource(request.Candidate, request.Scope);
        var candidate = request.Candidate;
        if (candidate.SubscriptionDelivery.WaitCandidate is { } waits)
        {
            if (!candidate.StandaloneIngress.CanonicalPayload.TryGetProperty("waitCandidate", out var waitEnvelope) ||
                !Same(waitEnvelope, System.Text.Json.JsonSerializer.SerializeToElement(waits, new System.Text.Json.JsonSerializerOptions(Elsa.Serialization.Core.JsonBaseline.Options))))
                throw new InvalidDataException("The ordinary wait candidate differs from its trusted captured source context.");
            if (request.Reservation is { } reservation && (reservation.StimulusType != waits.StimulusType || reservation.StimulusHash != waits.StimulusHash))
                throw new InvalidDataException("The ordinary wait candidate differs from the exact protected source reservation.");
        }
        if (request.ExpectedTriggerRevision <= 0 || candidate.StandaloneIngress.TriggerRevision != request.ExpectedTriggerRevision ||
            candidate.Status != RuntimePostCommitOutboxStatus.Pending || candidate.DeliveryFencingToken != 0 ||
            candidate.DeliveryAttemptCount != 0 || candidate.DeliveringOwnerId is not null || candidate.DeliveredAt is not null ||
            (!allowEmpty && candidate.SubscriptionDelivery.Recipients.Count == 0) || candidate.SubscriptionDelivery.Progress.Any(progress =>
                progress.Phase != RuntimeRecipientPhase.Pending || progress.AttemptCount != 0 || progress.RecoveryState != RuntimeRecipientRecoveryState.None) ||
            candidate.SubscriptionDelivery.ControlFacts is not null ||
            request.Targets.Any(target => target is null) || request.Targets.Select(target => target.SubscriptionId).Distinct(StringComparer.Ordinal).Count() != request.Targets.Count)
            throw new InvalidDataException("Ingress admission requires one new complete pending candidate.");
        var source = candidate.StandaloneIngress;
        if (source.CanonicalPayload.ValueKind != JsonValueKind.Object || !source.CanonicalPayload.TryGetProperty("payload", out var payload) ||
            !source.CanonicalPayload.TryGetProperty("metadata", out var metadata) || metadata.ValueKind != JsonValueKind.Object ||
            !source.CanonicalPayload.TryGetProperty("submittedIntent", out var submittedIntent) || submittedIntent.ValueKind == JsonValueKind.Undefined ||
            !source.CanonicalPayload.TryGetProperty("source", out var sourceEnvelope) ||
            RuntimeStandaloneIngressSource.ComputeRequestFingerprint(source.Scope, source.TenantId, source.TriggerId, source.SourceFamily,
                source.SourceKey, source.PayloadSchema, submittedIntent, source.SourceActorAttribution) != source.RequestFingerprint ||
            !Elsa.Serialization.Core.JsonCanonicalForm.Equals(sourceEnvelope, JsonSerializer.SerializeToElement(new
            {
                family = source.SourceFamily, key = source.SourceKey, recordedAt = source.RecordedAt, actor = source.SourceActorAttribution
            }, new JsonSerializerOptions(Elsa.Serialization.Core.JsonBaseline.Options))))
            throw new InvalidDataException("The prepared source envelope differs from its exact submitted intent.");
    }

    internal static RuntimeIngressAdmissionPolicy Policy(StandaloneTrigger trigger)
    {
        if (trigger.TypeKey != "http") return RuntimeIngressAdmissionPolicy.Independent;
        if (!trigger.Configuration.TryGetProperty("http", out var http) || !http.TryGetProperty("mode", out var mode))
            throw new InvalidDataException("An HTTP trigger requires its canonical response mode.");
        if (mode.GetString() == "WorkflowResponse") return RuntimeIngressAdmissionPolicy.RequireAll;
        if (mode.GetString() != "AsyncFanOut") throw new NotSupportedException("The HTTP response mode is unsupported.");
        if (!http.TryGetProperty("admissionPolicy", out var policy) || policy.GetString() == "RequireAll") return RuntimeIngressAdmissionPolicy.RequireAll;
        if (policy.GetString() == "AcceptAvailable") return RuntimeIngressAdmissionPolicy.AcceptAvailable;
        throw new NotSupportedException("The HTTP admission policy is unsupported.");
    }

    internal static void CheckAggregate(RuntimeIngressAdmissionRequest request, TriggerAggregate aggregate)
    {
        var source = request.Candidate.StandaloneIngress;
        var delivery = request.Candidate.SubscriptionDelivery;
        if (aggregate.Trigger.Id != source.TriggerId || aggregate.Trigger.TenantId != request.Scope.TenantId ||
            aggregate.Trigger.Revision != request.ExpectedTriggerRevision || aggregate.Trigger.AssociationRevision != source.AssociationGeneration ||
            aggregate.Trigger.DesiredState != TriggerDesiredState.Enabled || Policy(aggregate.Trigger) != source.AdmissionPolicy)
            throw new TriggerOperationException("conflict", "The trigger changed before admission; prepare its current associations again.");
        if (aggregate.Trigger.TypeKey is "timer" or "cron" && request.ScheduleClaim is null)
            throw new NotSupportedException("Resource schedules require their actual server-owned occurrence claim before admission.");
        if (aggregate.Trigger.TypeKey == "http" && (request.Reservation is null || request.Candidate.SubscriptionDelivery.WaitCandidate is null))
            throw new NotSupportedException("HTTP admission requires its protected route and complete authorized ordinary-wait observation.");
        if (!source.CanonicalPayload.TryGetProperty("trigger", out var triggerEnvelope) || !Elsa.Serialization.Core.JsonCanonicalForm.Equals(triggerEnvelope,
            JsonSerializer.SerializeToElement(new
            {
                aggregate.Trigger.Id, aggregate.Trigger.Name, aggregate.Trigger.TypeKey, aggregate.Trigger.SchemaVersion,
                aggregate.Trigger.Revision, aggregate.Trigger.ConfigurationRevision, aggregate.Trigger.AssociationRevision, aggregate.Trigger.Configuration
            }, new JsonSerializerOptions(Elsa.Serialization.Core.JsonBaseline.Options))))
            throw new InvalidDataException("The prepared trigger envelope differs from its actual resource revision.");
        var enabled = aggregate.Subscriptions.Where(subscription => subscription.Enabled).ToDictionary(subscription => subscription.Id, StringComparer.Ordinal);
        if (!enabled.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(request.Targets.Select(target => target.SubscriptionId)) ||
            !enabled.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(delivery.Recipients.Select(recipient => recipient.SubscriptionId)
                .Concat(delivery.Refusals.Select(refusal => refusal.SubscriptionId))))
            throw new InvalidDataException("Every enabled association requires one frozen accepted or refused outcome and a target observation.");
        foreach (var target in request.Targets)
        {
            var subscription = enabled[target.SubscriptionId];
            if (target.DefinitionId != subscription.DefinitionId || target.SlotName != subscription.SlotName ||
                target.Slot is { } slot && (slot.WorkflowDefinitionId != target.DefinitionId || slot.SlotName != target.SlotName))
                throw new InvalidDataException("A target observation differs from its resource-owned association.");
        }
        foreach (var refusal in delivery.Refusals)
            if (refusal.SubscriptionRevision != enabled[refusal.SubscriptionId].Revision)
                throw new InvalidDataException("A refused association changed before admission.");
        foreach (var recipient in delivery.Recipients)
        {
            var subscription = enabled[recipient.SubscriptionId];
            if (subscription.Revision != recipient.SubscriptionRevision || subscription.MappingRevision != recipient.MappingRevision ||
                subscription.DefinitionId != recipient.LogicalDefinitionId || recipient.MappingVersion != 1 ||
                subscription.Grant is not { Status: TriggerGrantStatus.Granted } grant || grant.Revision != recipient.GrantRevision ||
                grant.SourceTypeKey != aggregate.Trigger.TypeKey || recipient.TenantId != request.Scope.TenantId)
                throw new TriggerOperationException("conflict", "A selected association or invocation grant changed before admission.");
            var expectedAuthority = new WorkflowExecutionAuthoritySnapshot("standalone-trigger:" + aggregate.Trigger.Id,
                source.SourceActorAttribution.RootInitiator, new Dictionary<string, string>
                {
                    ["triggerId"] = aggregate.Trigger.Id, ["subscriptionId"] = subscription.Id,
                    ["grantId"] = subscription.Grant!.Id, ["sourceFamily"] = source.SourceFamily
                });
            if (!Same(expectedAuthority, recipient.Authority) || recipient.RecipientId != recipient.StartIdentity.Digest)
                throw new InvalidDataException("The accepted authority differs from its resource-owned invocation grant.");
        }
    }

    internal static void CheckTarget(RuntimeIngressAdmissionRequest request, RuntimeIngressTargetObservation target,
        WorkflowActivationSlot? actualSlot, WorkflowExecutableSourceReference? actualReference, DateTimeOffset now)
        => CheckTarget(request.Candidate.SubscriptionDelivery, request.Scope, target, actualSlot, actualReference, now);

    internal static void CheckTarget(RuntimeSubscriptionDelivery delivery, TriggerScope scope, RuntimeIngressTargetObservation target,
        WorkflowActivationSlot? actualSlot, WorkflowExecutableSourceReference? actualReference, DateTimeOffset now)
    {
        if (!Same(target.Slot, actualSlot) || !Same(target.SourceReference, actualReference))
            throw new TriggerOperationException("conflict", "A target publication changed before admission.");
        var recipient = delivery.Recipients.SingleOrDefault(item => item.SubscriptionId == target.SubscriptionId);
        if (recipient is null) return;
        if (actualSlot is not { ActiveActivationId: not null } || actualReference is null ||
            actualSlot.SlotId != recipient.SlotId || actualSlot.Revision != recipient.SlotRevision || actualSlot.ActiveActivationId != recipient.ActivationId ||
            actualReference.Scope != WorkflowExecutableReferenceScope.Published || !actualReference.IsLive(now) ||
            actualReference.TenantId != scope.TenantId || actualReference.ActivationId != actualSlot.ActiveActivationId ||
            actualReference.SlotId != actualSlot.SlotId || actualReference.DefinitionId != target.DefinitionId ||
            actualReference.ArtifactId != recipient.Material.ArtifactId || WorkflowExecutableSourceProvenance.From(actualReference) != recipient.SourceProvenance)
            throw new TriggerOperationException("conflict", "The accepted target is no longer the exact live publication in this tenant.");
    }

    internal static void CheckMaterial(RuntimeSubscriptionRecipient recipient, RuntimeExecutionMaterial material)
    {
        if (material.Identity != recipient.Material || material.NativeWorkflow is null)
            throw new InvalidDataException("Accepted target material differs from its complete exact capture.");
        var contract = material.NativeWorkflow.InputContract ??
            throw new NotSupportedException("Standalone ingress requires a declared target input contract.");
        if (RuntimeIngressAdmission.ComputeInputContractFingerprint(contract) != recipient.InputContractFingerprint)
            throw new InvalidDataException("The accepted input contract differs from actual target material.");
    }

    internal static RuntimePostCommitOutboxItem CheckClaim(RuntimePostCommitOutboxItem item, RuntimeDeliverySourceContext source, DateTimeOffset now)
    {
        if (item.OutboxItemId != source.SourceOutboxItemId || item.StandaloneIngress.Scope != source.Scope || item.SourceFingerprint != source.SourceFingerprint ||
            item.Status != RuntimePostCommitOutboxStatus.Delivering || item.DeliveringOwnerId != source.Claim.OwnerId ||
            item.DeliveryFencingToken != source.Claim.FencingToken || item.DeliveryVisibleAfter is not { } deadline || deadline <= now)
            throw new RuntimePostCommitOutboxStaleClaimException(item.OutboxItemId, source.Claim.OwnerId, source.Claim.FencingToken,
                item.DeliveringOwnerId, item.DeliveryFencingToken, item.Status);
        CheckSource(item, source.Scope);
        return item;
    }

    internal static RuntimeCommittedRecipient Committed(RuntimePostCommitOutboxItem item, RuntimeCommittedRecipientAuthority authority)
    {
        CheckSource(item, authority.Scope);
        var delivery = item.SubscriptionDelivery;
        if (item.OutboxItemId != authority.SourceOutboxItemId || item.SourceFingerprint != authority.SourceFingerprint || delivery.SelectionFingerprint != authority.SelectionFingerprint)
            throw new InvalidDataException("The committed authority differs from the physical accepted source.");
        var recipient = delivery.Recipients.SingleOrDefault(candidate => candidate.RecipientId == authority.RecipientId) ??
            throw new InvalidDataException("The accepted recipient does not exist.");
        var progress = delivery.Progress.Single(candidate => candidate.RecipientId == recipient.RecipientId);
        if (progress.Seal is not { } seal || seal.Fingerprint != authority.SealFingerprint)
            throw new InvalidDataException("The immutable dispatch commitment does not exist or differs.");
        return new(item, recipient, seal);
    }

    internal static RuntimePostCommitOutboxItem RecordFailure(RuntimePostCommitOutboxItem item, string id,
        RuntimeRecipientRecoveryState recoveryState, string code, DateTimeOffset? retryAt)
    {
        if (!Enum.IsDefined(recoveryState) || recoveryState == RuntimeRecipientRecoveryState.None || string.IsNullOrWhiteSpace(code) ||
            code.Length > 128 || code.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '-' or '_')))
            throw new ArgumentException("Recipient failures require a typed recovery state and sanitized diagnostic code.");
        var delivery = item.SubscriptionDelivery;
        var current = delivery.Progress.SingleOrDefault(progress => progress.RecipientId == id) ?? throw new InvalidDataException("The recipient was not accepted.");
        if (current.Phase is RuntimeRecipientPhase.TargetAccepted or RuntimeRecipientPhase.CancelledBeforeDispatch) return item;
        return item.WithSubscriptionDelivery(delivery.WithProgress(new RuntimeRecipientProgress(id, current.Phase, current.Seal, current.Receipt,
            checked(current.AttemptCount + 1), retryAt, code, recoveryState) { PreparedStartAttempt = current.PreparedStartAttempt }));
    }

    internal static bool Same<T>(T? left, T? right) => Elsa.Serialization.Core.JsonCanonicalForm.Equals(JsonSerializer.SerializeToElement(left, options: Elsa.Serialization.Core.JsonBaseline.Options), JsonSerializer.SerializeToElement(right, options: Elsa.Serialization.Core.JsonBaseline.Options));
}
