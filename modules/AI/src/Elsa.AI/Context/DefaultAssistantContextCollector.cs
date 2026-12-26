using System.Text.Json;
using Elsa.Events.Core.Contracts;
using Elsa.AI.Core;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Providers;

namespace Elsa.AI.Context;

internal sealed class DefaultAssistantContextCollector(
    IInlineEventPublisher events,
    IAssistantContextSanitizer sanitizer,
    IAssistantPolicyEvaluator policyEvaluator,
    IAssistantAuditSink auditSink) : IAssistantContextCollector
{
    public async Task<AssistantResult<AssistantContextContribution>> CollectAsync(AssistantPolicy policy, AssistantContextRequest request, CancellationToken cancellationToken = default)
    {
        var availability = await policyEvaluator.EvaluateAvailabilityAsync(policy, cancellationToken);
        if (!availability.Allowed)
            return AssistantResult<AssistantContextContribution>.Failure("assistant.disabled", "Assistant features are disabled by host policy.", 403);

        if (request.Disclosure is { } disclosure)
        {
            // A provider SDK may retain the old transcript. Omitting an obsolete snapshot from
            // today's projection cannot establish that the old disclosure is still permitted.
            var original = await policyEvaluator.EvaluateContextAsync(policy, disclosure.Context, cancellationToken);
            if (!original.Allowed)
            {
                var denied = original.Violations.Select(x => new AssistantContributionDiagnostic("host", x.Code, x.Message, true)).ToArray();
                return new(new([], denied), new("assistant.context.incomplete", "Current host policy withholds retained resource evidence.", 403));
            }
        }

        var collecting = new AssistantContextCollecting(request);
        await events.Publish(collecting, cancellationToken);
        // A marker counts only where CollectAssistantContext recorded it for a source's own diagnostic; any other is cleared.
        var diagnostics = collecting.Diagnostics
            .Select(x => x.OwnerUnavailable && !AssistantContextOwnerMarkers.IsRecorded(collecting, x) ? x with { OwnerUnavailable = false } : x)
            .ToList();
        var sanitized = await sanitizer.SanitizeAsync(collecting.Attachments.ToList(), cancellationToken);
        foreach (var attachment in sanitized.Where(x => x.Sensitivity == AssistantContextSensitivity.SecretRedacted))
            diagnostics.Add(new(attachment.ModuleId, "assistant.context.redacted", "Secret context was redacted before provider use.", false));
        IReadOnlyCollection<AssistantContextAttachment> attachments;
        try
        {
            attachments = sanitized.Select(x => x with
            {
                Content = x.Content?.Clone(),
                References = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(x.References.ToDictionary()),
                AssistantScopes = Array.AsReadOnly(x.AssistantScopes.ToArray())
            }).ToList();
            if (attachments.Count > 32 || attachments.Any(x => x.Summary.Length > 4096 || (x.Content?.GetRawText().Length ?? 4) > 32768))
                diagnostics.Add(new("host", "assistant.context.budget_exceeded", "The module context exceeds the supported candidate budget; use a bounded contribution or authorized detail tool.", true));
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new AssistantContributionException("A context source returned content that cannot be transported as JSON.", ex);
        }
        var decision = await policyEvaluator.EvaluateContextAsync(policy, attachments, cancellationToken);
        foreach (var violation in decision.Violations)
            diagnostics.Add(new("host", violation.Code, violation.Message, true));
        var requiredFailures = diagnostics.Where(x => x.Required).ToList();
        var contribution = new AssistantContextContribution(attachments, diagnostics);
        await auditSink.EmitAsync(new(
            AssistantProviderPrimitives.NewId(),
            requiredFailures.Count == 0 ? AssistantAuditEventKind.ContextCollected : AssistantAuditEventKind.ContextDenied,
            request.SessionId, null,
            requiredFailures.Count == 0 ? "Context admitted through installed modules and host policy." : "Required context admission failed.",
            DateTimeOffset.UtcNow,
            new Dictionary<string, string> { ["attachmentCount"] = attachments.Count.ToString(), ["diagnosticCount"] = diagnostics.Count.ToString() }), cancellationToken);
        if (requiredFailures.Count == 0)
            return AssistantResult<AssistantContextContribution>.Success(contribution);
        // An owner that could not decide stays a refusal, but reports as unavailable with its own stable code and the
        // engine's fixed message, never its own text. Only when every required failure says so: any definite refusal,
        // host diagnostic or reserved code keeps the ordinary incomplete-context failure exactly.
        if (requiredFailures.All(x => x.OwnerUnavailable && AssistantContextOwnerMarkers.IsRecorded(collecting, x)))
            return new(contribution, AssistantContextOwnerMarkers.Unavailable(requiredFailures[0].Code));
        return new(contribution, new("assistant.context.incomplete", string.Join(" ", requiredFailures.Select(x => x.Message)), 400));
    }
}
