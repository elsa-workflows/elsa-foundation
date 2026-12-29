using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Services.Triggers;
using Microsoft.AspNetCore.DataProtection;
using static Elsa.Workflows.Runtime.Api.StandaloneTriggers.TriggerManagement;

namespace Elsa.Workflows.Runtime.Api.StandaloneTriggers;

/// <summary>Authorized read/control projection over the selected actual source provider; owns no delivery storage.</summary>
internal sealed class TriggerDeliveryOperations(IStandaloneTriggerStore resources, ITriggerRequestAccess access,
    IStandaloneTriggerTargetDiscovery targets, IDataProtectionProvider protection, TimeProvider time,
    IRuntimeIngressDeliveryStore? ingress = null, IRuntimePreparedStandaloneRunReader? preparedRuns = null)
{
    private readonly IDataProtector previews = protection.CreateProtector("Elsa.StandaloneTriggers.DeliveryPreview.v1");
    private readonly IDataProtector cursors = protection.CreateProtector("Elsa.StandaloneTriggers.DeliveryCursor.v1");
    internal bool SupportsInspection => ingress?.SupportsInspection == true;
    internal bool SupportsControls => ingress?.SupportsControls == true;

    internal async ValueTask<TriggerPage<TriggerDeliveryView>> ListAsync(string? triggerId, int limit, string? after, CancellationToken ct)
    {
        RequireInspection();
        if (limit is < 1 or > 100) throw Invalid("Page size must be between 1 and 100.");
        if (triggerId is not null) _ = await RequireResourceAsync(triggerId, TriggerPermissions.DeliveriesRead, ct);
        var sourceAfter = after is null ? null : ReadCursor(after, triggerId).SourceAfter;
        var output = new List<TriggerDeliveryView>();
        for (var scanned = 0; scanned < 100 && output.Count < limit; scanned++)
        {
            var page = await ingress!.ListDeliveriesAsync(access.Scope, new(triggerId, 1, sourceAfter), ct);
            if (page.Items.SingleOrDefault() is not { } source)
            {
                if (page.Next is null) return new(output, null);
                sourceAfter = page.Next;
                continue;
            }
            sourceAfter = source.OutboxItemId;
            var resource = await resources.FindAsync(access.Scope, source.StandaloneIngress.TriggerId, ct);
            if (resource is not null && await access.HasAsync(TriggerPermissions.DeliveriesRead, resource.Trigger, ct))
                output.Add(await ViewAsync(source, resource, ct));
        }
        return new(output, ProtectCursor(new(access.Subject, access.Scope, triggerId, sourceAfter)));
    }

    internal async ValueTask<TriggerDeliveryView> ReadAsync(string id, CancellationToken ct)
    {
        RequireInspection();
        var source = await ingress!.FindDeliveryAsync(access.Scope, id, ct) ?? throw Missing();
        var resource = await RequireResourceAsync(source.StandaloneIngress.TriggerId, TriggerPermissions.DeliveriesRead, ct);
        return await ViewAsync(source, resource, ct);
    }

    internal async ValueTask<TriggerPreview> PreviewAsync(string triggerId, JsonElement request, CancellationToken ct)
    {
        RequireControls();
        var command = Property(request, "command"); var kind = Kind(command);
        var resource = await RequireResourceAsync(triggerId, Permission(kind), ct);
        if (Number(request, "expectedRevision") != resource.Trigger.Revision) throw Changed();
        var source = await ResolveAsync(Text(command, "deliveryId"), triggerId, ct);
        var expected = Select(source, command);
        var expires = time.GetUtcNow().AddMinutes(5);
        var proof = new TriggerDeliveryPreviewProof(access.Subject, access.Scope, triggerId, resource.Trigger.Revision,
            source.OutboxItemId, source.SourceFingerprint, source.SubscriptionDelivery.SelectionFingerprint, Fingerprint(command),
            Revision(source), expected, expires);
        var sealedCount = expected.Count(item => source.SubscriptionDelivery.Progress.Single(progress => progress.RecipientId == item.RecipientId).Seal is not null);
        var impact = new List<TriggerImpact>
        {
            new("Delivery", Description: Text(command, "deliveryId")),
            new("Selected recipients", After: expected.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("Dispatch commitments", After: sealedCount.ToString(System.Globalization.CultureInfo.InvariantCulture))
        };
        foreach (var selected in expected)
        {
            var recipient = source.SubscriptionDelivery.Recipients.Single(item => item.RecipientId == selected.RecipientId);
            var slot = SlotName(recipient);
            var readable = slot is not null && await access.HasAsync("workflows/runtime:read", new TriggerTargetResource(recipient.LogicalDefinitionId, slot), ct);
            impact.Add(new("Selected recipient", Description: readable
                ? $"Recipient: {recipient.RecipientId} · Captured target: {recipient.LogicalDefinitionId} / {slot} · Captured version: {recipient.SourceProvenance.SourceVersion ?? recipient.Material.ArtifactVersion} · Planned execution: {recipient.StartIdentity.WorkflowExecutionId}"
                : $"Recipient: {recipient.RecipientId} · Workflow details restricted.",
                Target: readable ? new(recipient.LogicalDefinitionId, slot!) : null));
        }
        impact.Add(new("Effect", Description: kind == RuntimeIngressControlKind.CancelPendingRecipients
            ? "Only selected unsealed new-root responsibility can be cancelled. Committed dispatch remains owed."
            : "Request recovery with the captured targets and inputs. This does not assert workflow execution started."));
        return new(previews.Protect(JsonSerializer.Serialize(proof, options: StandaloneTriggersApi.Json)), expires, resource.Trigger.Revision, proof.CommandFingerprint,
            true, impact, []);
    }

    internal async ValueTask<TriggerChangeResult> ApplyAsync(string triggerId, JsonElement request, CancellationToken ct)
    {
        RequireControls();
        var command = Property(request, "command"); var kind = Kind(command); var requestId = RequestId(request);
        var resource = await RequireResourceAsync(triggerId, Permission(kind), ct);
        var source = await ResolveAsync(Text(command, "deliveryId"), triggerId, ct);
        var fingerprint = Fingerprint(new { Operation = "ApplyTriggerChange", TriggerId = triggerId, ExpectedRevision = Number(request, "expectedRevision"), Command = command });
        var replay = source.SubscriptionDelivery.ControlFacts?.Receipts.SingleOrDefault(receipt => receipt.ActorId == access.Subject && receipt.RequestId == requestId);
        IReadOnlyList<RuntimeIngressRecipientExpectation> expected;
        if (replay is not null)
        {
            if (replay.RequestFingerprint != fingerprint || replay.Kind != kind) throw Changed();
            return ControlResult(replay, true);
        }
        else
        {
            TriggerDeliveryPreviewProof proof;
            try { proof = JsonSerializer.Deserialize<TriggerDeliveryPreviewProof>(previews.Unprotect(Text(request, "previewId")), options: StandaloneTriggersApi.Json) ?? throw Changed(); }
            catch (Exception exception) when (exception is System.Security.Cryptography.CryptographicException or JsonException or FormatException) { throw Changed(); }
            expected = Select(source, command);
            if (proof.Actor != access.Subject || proof.Scope != access.Scope || proof.TriggerId != triggerId ||
                proof.TriggerRevision != resource.Trigger.Revision || proof.TriggerRevision != Number(request, "expectedRevision") ||
                proof.SourceId != source.OutboxItemId || proof.SourceFingerprint != source.SourceFingerprint ||
                proof.SelectionFingerprint != source.SubscriptionDelivery.SelectionFingerprint || proof.CommandFingerprint != Fingerprint(command) ||
                proof.DeliveryRevision != Revision(source) || proof.ExpiresAt <= time.GetUtcNow() ||
                Fingerprint(proof.Recipients) != Fingerprint(expected)) throw Changed();
        }
        var result = await ingress!.ControlAsync(new(access.Scope, source.OutboxItemId, source.SourceFingerprint,
            source.SubscriptionDelivery.SelectionFingerprint, triggerId, access.Subject, requestId, fingerprint, kind, expected)
            { ExpectedTriggerRevision = Number(request, "expectedRevision") }, ct);
        return ControlResult(result.Receipt, result.Replayed);

        TriggerChangeResult ControlResult(RuntimeIngressControlReceipt receipt, bool replayed) =>
            new(requestId, replayed ? "AlreadyApplied" : "Applied", Number(request, "expectedRevision"), null,
                Effects: JsonSerializer.SerializeToElement(receipt.Recipients.Select(outcome => new { recipientId = outcome.RecipientId, outcome = Outcome(kind, outcome.Outcome),
                    message = "The source control receipt was committed; it does not assert workflow completion." }).ToArray(), options: StandaloneTriggersApi.Json));
    }

    private async ValueTask<TriggerDeliveryView> ViewAsync(RuntimePostCommitOutboxItem source, TriggerAggregate resource, CancellationToken ct)
    {
        var trigger = resource.Trigger;
        var delivery = source.SubscriptionDelivery;
        var recipients = new List<TriggerRecipientView>();
        var retry = SupportsControls && await access.HasAsync(TriggerPermissions.Retry, trigger, ct);
        var cancel = SupportsControls && await access.HasAsync(TriggerPermissions.Cancel, trigger, ct);
        foreach (var recipient in delivery.Recipients)
        {
            var progress = delivery.Progress.Single(item => item.RecipientId == recipient.RecipientId);
            var slotName = SlotName(recipient);
            var readable = slotName is not null && await access.HasAsync("workflows/runtime:read", new TriggerTargetResource(recipient.LogicalDefinitionId, slotName), ct);
            var findings = new List<TriggerFinding>();
            if (progress.LastFailureCode is { } failure)
                findings.Add(new(SafeCode(failure), progress.Phase == RuntimeRecipientPhase.TargetRefused
                    ? "The workflow's activation strategy allows one active run, and one was active. This start is not repeated."
                    : "Recipient recovery requires attention."));
            TriggerExecutionReference? execution = null; string? currentVersion = null; string? targetDisplayName = null;
            if (readable)
            {
                var current = await targets.DescribeAsync(access.Scope, recipient.LogicalDefinitionId, slotName!, ct);
                currentVersion = current?.Version; targetDisplayName = current?.DisplayName;
                execution = await ExecutionAsync(recipient, progress, ct);
            }
            else findings.Add(new("TargetDetailsRestricted", "Workflow details require ordinary workflow read permission."));
            var owed = progress.Phase is RuntimeRecipientPhase.Pending or RuntimeRecipientPhase.DispatchCommitted;
            var dispatch = execution is not null ? "Started" : progress.Phase switch
            {
                RuntimeRecipientPhase.Pending => "NotDispatched", RuntimeRecipientPhase.DispatchCommitted => "DispatchCommitted",
                RuntimeRecipientPhase.CancelledBeforeDispatch => "Cancelled", RuntimeRecipientPhase.TargetAccepted => "Started",
                RuntimeRecipientPhase.TargetRefused => "Refused",
                _ => "AdmissionUnknown"
            };
            recipients.Add(new(recipient.RecipientId, RuntimeIngressInspection.RecipientRevision(progress), recipient.SubscriptionId,
                readable ? new(recipient.LogicalDefinitionId, slotName!) : null,
                readable ? recipient.SourceProvenance.SourceVersion ?? recipient.Material.ArtifactVersion : null, currentVersion,
                "Accepted", dispatch, readable ? recipient.StartIdentity.WorkflowExecutionId : null, execution, findings,
                [new("RetryRecipients", retry && owed, owed ? null : "NotEligible"),
                 new("CancelPendingRecipients", cancel && progress.Phase == RuntimeRecipientPhase.Pending,
                     progress.Phase == RuntimeRecipientPhase.Pending ? null : progress.Seal is not null ? "DispatchCommitted" : "NotEligible")], progress.RetryAt, progress.AttemptCount, targetDisplayName));
        }
        foreach (var item in delivery.Refusals)
        {
            // A matching immutable association revision proves its logical target; a later edit cannot rewrite admission history.
            var association = resource.Subscriptions.SingleOrDefault(row => row.Id == item.SubscriptionId &&
                row.TriggerId == trigger.Id && row.Revision == item.SubscriptionRevision);
            TriggerTargetSelector? target = null; string? displayName = null; string? currentVersion = null;
            var findings = new List<TriggerFinding> { new(SafeCode(item.ReasonCode), "This association was refused during source admission.") };
            if (association is null)
                findings.Add(new("AssociationDetailsUnavailable", "The association changed or its historical target details are unavailable."));
            else if (await access.HasAsync("workflows/runtime:read", new TriggerTargetResource(association.DefinitionId, association.SlotName), ct))
            {
                target = new(association.DefinitionId, association.SlotName);
                var current = await targets.DescribeAsync(access.Scope, association.DefinitionId, association.SlotName, ct);
                displayName = current?.DisplayName; currentVersion = current?.Version;
            }
            else findings.Add(new("TargetDetailsRestricted", "Workflow details require ordinary workflow read permission."));
            recipients.Add(new("refused:" + item.SubscriptionId, item.SubscriptionRevision, item.SubscriptionId, target,
                null, currentVersion, "Refused", "NotDispatched", null, null, findings, [], TargetDisplayName: displayName));
        }
        var ingressSource = source.StandaloneIngress;
        var transport = delivery.ControlFacts?.Transport.OrderBy(item => item.ObservedAt).LastOrDefault();
        return new(source.OutboxItemId, Revision(source), trigger.Id, trigger.Name, ingressSource.TriggerRevision, ingressSource.SourceKey,
            delivery.Refusals.Count > 0 ? delivery.Recipients.Count > 0 ? "PartiallyAccepted" : "Refused" : "Accepted",
            ingressSource.AdmissionPolicy.ToString(), delivery.Recipients.Count, delivery.Refusals.Count, source.RecordedAt,
            recipients, [], transport is null ? new("NotApplicable") : new(transport.State.ToString(), transport.StatusCode, transport.ObservedAt), trigger.Revision);
    }

    private async ValueTask<TriggerExecutionReference?> ExecutionAsync(RuntimeSubscriptionRecipient recipient,
        RuntimeRecipientProgress progress, CancellationToken ct)
    {
        if (progress.Receipt is not { } receipt || preparedRuns is null) return null;
        var run = await preparedRuns.ReadAsync(access.Scope, recipient, receipt, ct);
        return run is not null && run.WorkflowExecutionId == receipt.ActorReference && await access.HasAsync("workflows/runtime:read", run, ct)
            ? new(run.WorkflowExecutionId, "Workflow", run.Status.ToString(), receipt.ObservedAt,
                "/workflows/instances/" + Uri.EscapeDataString(run.WorkflowExecutionId))
            : null;
    }

    private static IReadOnlyList<RuntimeIngressRecipientExpectation> Select(RuntimePostCommitOutboxItem source, JsonElement command)
    {
        if (Number(command, "expectedDeliveryRevision") != Revision(source)) throw Changed();
        var values = Array(Property(command, "recipients")).EnumerateArray().ToArray();
        if (values.Length is < 1 or > 500) throw Invalid("Choose between 1 and 500 recipients.");
        var result = new List<RuntimeIngressRecipientExpectation>();
        foreach (var value in values)
        {
            var id = Text(value, "recipientId");
            var recipient = source.SubscriptionDelivery.Recipients.SingleOrDefault(item => item.RecipientId == id);
            var progress = source.SubscriptionDelivery.Progress.SingleOrDefault(item => item.RecipientId == id);
            if (recipient is null || progress is null || RuntimeIngressInspection.RecipientRevision(progress) != Number(value, "expectedRevision")) throw Changed();
            result.Add(new(id, RuntimeIngressInspection.ProgressFingerprint(progress)));
        }
        if (result.Select(item => item.RecipientId).Distinct(StringComparer.Ordinal).Count() != result.Count) throw Invalid("Recipient identities must be distinct.");
        return result.OrderBy(item => item.RecipientId, StringComparer.Ordinal).ToArray();
    }
    private async ValueTask<RuntimePostCommitOutboxItem> ResolveAsync(string id, string triggerId, CancellationToken ct) =>
        await ingress!.FindDeliveryAsync(access.Scope, id, ct) is { } source && source.StandaloneIngress.TriggerId == triggerId ? source : throw Missing();
    private async ValueTask<TriggerAggregate> RequireResourceAsync(string id, string permission, CancellationToken ct)
    {
        var resource = await resources.FindAsync(access.Scope, id, ct) ?? throw Missing();
        await access.RequireAsync(permission, resource.Trigger, ct, mask: true);
        return resource; // Tombstones retain history authority independently of normal resource browsing.
    }
    private TriggerDeliveryCursor ReadCursor(string value, string? triggerId)
    {
        try
        {
            var cursor = JsonSerializer.Deserialize<TriggerDeliveryCursor>(cursors.Unprotect(value), options: StandaloneTriggersApi.Json) ?? throw Missing();
            if (cursor.Actor != access.Subject || cursor.Scope != access.Scope || cursor.TriggerId != triggerId) throw Invalid("The delivery cursor belongs to another query.");
            return cursor;
        }
        catch (Exception exception) when (exception is System.Security.Cryptography.CryptographicException or JsonException) { throw Invalid("The delivery cursor is invalid."); }
    }
    private string ProtectCursor(TriggerDeliveryCursor value) => cursors.Protect(JsonSerializer.Serialize(value, options: StandaloneTriggersApi.Json));
    private static string? SlotName(RuntimeSubscriptionRecipient recipient)
    {
        var prefix = $"activation-slot:{recipient.LogicalDefinitionId.Length}:{recipient.LogicalDefinitionId}:";
        if (!recipient.SlotId.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var value = recipient.SlotId[prefix.Length..]; var separator = value.IndexOf(':');
        return separator > 0 && int.TryParse(value[..separator], System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var length) && length > 0 && value[(separator + 1)..] is var slot && !string.IsNullOrWhiteSpace(slot) && slot.Length == length &&
            WorkflowActivationSlotIdentity.Create(recipient.LogicalDefinitionId, slot) == recipient.SlotId ? slot : null;
    }
    internal static long Revision(RuntimePostCommitOutboxItem source)
    {
        var delivery = source.SubscriptionDelivery;
        return checked(1 + delivery.Progress.Sum(RuntimeIngressInspection.RecipientRevision) +
            (delivery.ControlFacts?.Receipts.Count ?? 0) + (delivery.ControlFacts?.Transport.Count ?? 0));
    }
    private static RuntimeIngressControlKind Kind(JsonElement command) => Text(command, "kind") switch
    { "RetryRecipients" => RuntimeIngressControlKind.RetryRecipients, "CancelPendingRecipients" => RuntimeIngressControlKind.CancelPendingRecipients, _ => throw Invalid("Choose a supported delivery control.") };
    private static string Permission(RuntimeIngressControlKind kind) => kind == RuntimeIngressControlKind.RetryRecipients ? TriggerPermissions.Retry : TriggerPermissions.Cancel;
    private static string Outcome(RuntimeIngressControlKind kind, RuntimeIngressControlOutcome outcome) => outcome switch
    { RuntimeIngressControlOutcome.RetryScheduled => "RetryRequested", RuntimeIngressControlOutcome.DeliveryInProgress => "AlreadyRequested",
        RuntimeIngressControlOutcome.Cancelled => "Cancelled", RuntimeIngressControlOutcome.DispatchCommitted => "DispatchCommitted",
        RuntimeIngressControlOutcome.AlreadyAccepted => kind == RuntimeIngressControlKind.RetryRecipients ? "AlreadyAdmitted" : "TargetAccepted", _ => "NotEligible" };
    private static string SafeCode(string value) => value.Length <= 100 && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_') ? value : "DeliveryUnavailable";
    private void RequireInspection() { if (!SupportsInspection) throw new TriggerOperationException("unavailable", "Physical delivery inspection is not available in this composition."); }
    private void RequireControls() { if (!SupportsControls) throw new TriggerOperationException("unavailable", "Protected delivery controls are not available in this composition."); }
    private static TriggerOperationException Missing() => new("missing", "Trigger delivery not found.");
    private static TriggerOperationException Changed() => new("conflict", "The reviewed resource or delivery state changed; reload it.");
    private static TriggerOperationException Invalid(string message) => new("validation", message);
}
