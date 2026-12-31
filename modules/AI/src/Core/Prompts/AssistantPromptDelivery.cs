using System.Text.Json;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Capabilities;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Elsa.Serialization.Core;

namespace Elsa.AI.Core.Prompts;

/// <summary>
/// Accepts a user's prompt into a session: applies the policy, collects the context and records the pending message.
/// Streaming the session then starts the turn. The caller must already have established that the user owns the session.
/// </summary>
public sealed class AssistantPromptDelivery(
    IAssistantSessionService sessions,
    IAssistantPolicyEvaluator policies,
    IAssistantCapabilityCatalog capabilities,
    IAssistantContextCollector contexts,
    IAssistantTurnRegistry turns,
    IAssistantTurnStateStore turnStates,
    IAssistantAuditSink audit)
{
    /// <summary>Records the prompt, or answers why nothing was recorded. A repeated delivery returns the message it was accepted as.</summary>
    public async Task<AssistantResult<AssistantAcceptedPrompt>> DeliverAsync(AssistantSession session, AssistantPrompt prompt, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(prompt.RequestId) && string.IsNullOrWhiteSpace(prompt.Fingerprint))
            throw new ArgumentException($"A prompt with a {nameof(prompt.RequestId)} needs a {nameof(prompt.Fingerprint)}, or another prompt with the same identity would count as a repetition.", nameof(prompt));
        if (await FindDeliveredAsync(session, prompt, cancellationToken) is { } delivered)
            return await RepeatAsync(delivered, prompt, cancellationToken);
        if (turns.IsActive(session.Id) || await turnStates.FindAsync(session.Id, cancellationToken) is not null)
            return Refused("assistant.session.busy", "Finish or resolve the current turn before sending another prompt.");
        if (await FindDenialAsync(session, prompt, cancellationToken) is { } denial)
            return await DenyAsync(session, denial, cancellationToken);

        var context = await CollectContextAsync(session, prompt, cancellationToken);
        return context.Value is { } collected
            ? await RecordAsync(session, prompt, collected, cancellationToken)
            : new(null, context.Error);
    }

    private async Task<AssistantMessage?> FindDeliveredAsync(AssistantSession session, AssistantPrompt prompt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(prompt.RequestId))
            return null;
        var messages = await sessions.ListMessagesAsync(session.Id, cancellationToken);
        return messages.FirstOrDefault(x => x.Role == AssistantMessageRole.User && x.RequestId == prompt.RequestId);
    }

    private async Task<AssistantResult<AssistantAcceptedPrompt>> RepeatAsync(AssistantMessage delivered, AssistantPrompt prompt, CancellationToken cancellationToken)
    {
        if (delivered.DeliveryFingerprint != prompt.Fingerprint)
            return Refused("assistant.message.delivery_conflict", "This prompt delivery identity was reused with different input.");
        // The first delivery can have failed between recording the message and retaining its context. Retain only that
        // message's own context; the store deduplicates by attachment identity.
        await sessions.AddContextAsync(delivered.SessionId, delivered.Context, cancellationToken);
        return AssistantResult<AssistantAcceptedPrompt>.Success(new(delivered,
            [new("assistant.message.duplicate", "This delivery was already accepted; it does not authorize another turn.", prompt.RequestId)]));
    }

    private async Task<AssistantPolicyDecision?> FindDenialAsync(AssistantSession session, AssistantPrompt prompt, CancellationToken cancellationToken)
    {
        var availability = await policies.EvaluateAvailabilityAsync(session.Policy, cancellationToken);
        if (!availability.Allowed)
            return availability;
        var installed = await capabilities.ListAsync(cancellationToken);
        foreach (var capabilityId in prompt.CapabilityIds)
        {
            if (!installed.Any(x => x.Id == capabilityId))
                return new(false, [new("assistant.capability.unavailable", "No installed module contributes the requested capability.", capabilityId)]);
            var decision = await policies.EvaluateCapabilityAsync(session.Policy, capabilityId, cancellationToken);
            if (!decision.Allowed)
                return decision;
        }
        return null;
    }

    private async Task<AssistantResult<AssistantAcceptedPrompt>> DenyAsync(AssistantSession session, AssistantPolicyDecision denial, CancellationToken cancellationToken)
    {
        await audit.EmitAsync(new(
            AssistantProviderPrimitives.NewId(),
            AssistantAuditEventKind.ContextDenied,
            session.Id,
            null,
            "Assistant request denied by policy.",
            DateTimeOffset.UtcNow,
            denial.Violations.Select((violation, index) => (Key: $"{index}:{violation.Code}", violation.Message)).ToDictionary(x => x.Key, x => x.Message)),
            cancellationToken);
        return AssistantResult<AssistantAcceptedPrompt>.Failure("assistant.policyDenied", string.Join(" ", denial.Violations.Select(x => x.Message)), 403);
    }

    private async Task<AssistantResult<AssistantContextContribution>> CollectContextAsync(AssistantSession session, AssistantPrompt prompt, CancellationToken cancellationToken)
    {
        var requested = prompt.RetainedContextIds.ToHashSet(StringComparer.Ordinal);
        var retained = (await sessions.ListContextAsync(session.Id, cancellationToken)).Where(x => requested.Contains(x.Id)).ToList();
        if (requested.Except(retained.Select(x => x.Id), StringComparer.Ordinal).Any())
            return AssistantResult<AssistantContextContribution>.Failure("assistant.context.required_unavailable",
                "A requested retained context attachment is unavailable. Refresh the current context before retrying.", 409);

        var surface = prompt.Surface ?? new(session.Metadata.GetValueOrDefault("route", "/"),
            session.Metadata.GetValueOrDefault("resourceType"), session.Metadata.GetValueOrDefault("resourceId"));
        var inputs = new Dictionary<string, string>
        {
            ["route"] = surface.Route,
            ["resourceType"] = surface.ResourceType ?? string.Empty,
            ["resourceId"] = surface.ResourceId ?? string.Empty,
            ["selection"] = JsonSerializer.Serialize(surface.Selection, JsonBaseline.Options)
        };
        try
        {
            return await contexts.CollectAsync(session.Policy,
                new(session.Id, surface.Route, inputs) { CallerAttachments = [.. retained, .. prompt.Context] }, cancellationToken);
        }
        catch (AssistantContributionException)
        {
            return AssistantResult<AssistantContextContribution>.Failure("assistant.context.composition_invalid",
                "Installed module context contributions conflict or cannot be transported.", 409);
        }
    }

    private async Task<AssistantResult<AssistantAcceptedPrompt>> RecordAsync(AssistantSession session, AssistantPrompt prompt, AssistantContextContribution collected,
        CancellationToken cancellationToken)
    {
        var context = collected.Attachments;
        var clients = context.Select(x => x.Client).OfType<AssistantClientBinding>().Distinct().ToList();
        AssistantMessage message;
        try
        {
            message = await sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, prompt.Content, AssistantMessageStatus.Pending,
                prompt.CapabilityIds.FirstOrDefault(), context.Select(x => x.Id).ToList(), context)
            {
                RequestId = prompt.RequestId,
                Source = prompt.Source,
                Client = clients.Count == 1 ? clients[0] : null,
                PromptMode = prompt.PromptMode,
                DeliveryFingerprint = prompt.Fingerprint,
                HasDisclosureProvenance = true,
                // The evaluators and collectors above authorized this delivery under the revision the session was read with.
                ExpectedPolicyRevision = session.PolicyRevision
            }, cancellationToken);
        }
        catch (AssistantSessionPolicyChangedException)
        {
            return Refused(AssistantSessionPolicyChangedException.Code,
                "The session policy changed while this prompt was being authorized. Review the current policy and send it again.");
        }
        catch (AssistantContributionException)
        {
            return Refused("assistant.message.delivery_conflict", "Another prompt is pending, or this delivery identity conflicts with an accepted prompt.");
        }
        await sessions.AddContextAsync(session.Id, context, cancellationToken);
        return AssistantResult<AssistantAcceptedPrompt>.Success(new(message,
            collected.Diagnostics.Select(x => new AssistantViolation(x.Code, x.Message, x.ContributorId)).ToList()));
    }

    private static AssistantResult<AssistantAcceptedPrompt> Refused(string code, string message) =>
        AssistantResult<AssistantAcceptedPrompt>.Failure(code, message, 409);
}
