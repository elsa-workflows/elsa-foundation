using System.Text.Json;
using Elsa.Events.Core.Contracts;
using Elsa.Weaver.Core;
using Elsa.Weaver.Core.Audit;
using Elsa.Weaver.Core.Context;
using Elsa.Weaver.Core.Contributions;
using Elsa.Weaver.Core.Policy;
using Elsa.Weaver.Core.Providers;

namespace Elsa.Weaver.Context;

internal sealed class DefaultWeaverContextCollector(
    IInlineEventPublisher events,
    IWeaverContextSanitizer sanitizer,
    IWeaverPolicyEvaluator policyEvaluator,
    IWeaverAuditSink auditSink) : IWeaverContextCollector
{
    public async Task<WeaverResult<WeaverContextContribution>> CollectAsync(WeaverPolicy policy, WeaverContextRequest request, CancellationToken cancellationToken = default)
    {
        var availability = await policyEvaluator.EvaluateAvailabilityAsync(policy, cancellationToken);
        if (!availability.Allowed)
            return WeaverResult<WeaverContextContribution>.Failure("weaver.disabled", "Assistant features are disabled by host policy.", 403);

        if (request.Disclosure is { } disclosure)
        {
            // A provider SDK may retain the old transcript. Omitting an obsolete snapshot from
            // today's projection cannot establish that the old disclosure is still permitted.
            var original = await policyEvaluator.EvaluateContextAsync(policy, disclosure.Context, cancellationToken);
            if (!original.Allowed)
            {
                var denied = original.Violations.Select(x => new WeaverContributionDiagnostic("host", x.Code, x.Message, true)).ToArray();
                return new(new([], denied), new("weaver.context.incomplete", "Current host policy withholds retained resource evidence.", 403));
            }
        }

        var collecting = new WeaverContextCollecting(request);
        await events.Publish(collecting, cancellationToken);
        // A marker counts only where CollectWeaverContext recorded it for a source's own diagnostic; any other is cleared.
        var diagnostics = collecting.Diagnostics
            .Select(x => x.OwnerUnavailable && !WeaverContextOwnerMarkers.IsRecorded(collecting, x) ? x with { OwnerUnavailable = false } : x)
            .ToList();
        var sanitized = await sanitizer.SanitizeAsync(collecting.Attachments.ToList(), cancellationToken);
        foreach (var attachment in sanitized.Where(x => x.Sensitivity == WeaverContextSensitivity.SecretRedacted))
            diagnostics.Add(new(attachment.ModuleId, "weaver.context.redacted", "Secret context was redacted before provider use.", false));
        IReadOnlyCollection<WeaverContextAttachment> attachments;
        try
        {
            attachments = sanitized.Select(x => x with
            {
                Content = x.Content?.Clone(),
                References = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(x.References.ToDictionary()),
                WeaverScopes = Array.AsReadOnly(x.WeaverScopes.ToArray())
            }).ToList();
            if (attachments.Count > 32 || attachments.Any(x => x.Summary.Length > 4096 || (x.Content?.GetRawText().Length ?? 4) > 32768))
                diagnostics.Add(new("host", "weaver.context.budget_exceeded", "The module context exceeds the supported candidate budget; use a bounded contribution or authorized detail tool.", true));
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new WeaverContributionException("A context source returned content that cannot be transported as JSON.", ex);
        }
        var decision = await policyEvaluator.EvaluateContextAsync(policy, attachments, cancellationToken);
        foreach (var violation in decision.Violations)
            diagnostics.Add(new("host", violation.Code, violation.Message, true));
        var requiredFailures = diagnostics.Where(x => x.Required).ToList();
        var contribution = new WeaverContextContribution(attachments, diagnostics);
        await auditSink.EmitAsync(new(
            WeaverProviderPrimitives.NewId(),
            requiredFailures.Count == 0 ? WeaverAuditEventKind.ContextCollected : WeaverAuditEventKind.ContextDenied,
            request.SessionId, null,
            requiredFailures.Count == 0 ? "Context admitted through installed modules and host policy." : "Required context admission failed.",
            DateTimeOffset.UtcNow,
            new Dictionary<string, string> { ["attachmentCount"] = attachments.Count.ToString(), ["diagnosticCount"] = diagnostics.Count.ToString() }), cancellationToken);
        if (requiredFailures.Count == 0)
            return WeaverResult<WeaverContextContribution>.Success(contribution);
        // An owner that could not decide stays a refusal, but reports as unavailable with its own stable code and the
        // engine's fixed message, never its own text. Only when every required failure says so: any definite refusal,
        // host diagnostic or reserved code keeps the ordinary incomplete-context failure exactly.
        if (requiredFailures.All(x => x.OwnerUnavailable && WeaverContextOwnerMarkers.IsRecorded(collecting, x)))
            return new(contribution, WeaverContextOwnerMarkers.Unavailable(requiredFailures[0].Code));
        return new(contribution, new("weaver.context.incomplete", string.Join(" ", requiredFailures.Select(x => x.Message)), 400));
    }
}
