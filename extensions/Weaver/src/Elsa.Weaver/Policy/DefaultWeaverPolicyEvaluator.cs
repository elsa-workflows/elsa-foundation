using Elsa.Weaver.Core.Context;
using Elsa.Weaver.Core.Policy;

namespace Elsa.Weaver.Policy;

internal sealed class DefaultWeaverPolicyEvaluator : IWeaverPolicyEvaluator
{
    public ValueTask<WeaverPolicyDecision> EvaluateAvailabilityAsync(WeaverPolicy policy, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(new WeaverPolicyDecision(policy.Enabled, policy.Enabled ? [] : [new("weaver.disabled", "Assistant features are disabled by host policy.")]));

    public ValueTask<WeaverPolicyDecision> EvaluateContextAsync(WeaverPolicy policy, IReadOnlyCollection<WeaverContextAttachment> attachments, CancellationToken cancellationToken = default)
    {
        var violations = new List<WeaverViolation>();
        foreach (var attachment in attachments)
        {
            var kinds = policy.AllowedContextKinds;
            var normalized = attachment.ContentType.Replace('-', '.');
            if (!kinds.Contains("*", StringComparer.Ordinal) && !kinds.Contains(attachment.Source, StringComparer.OrdinalIgnoreCase)
                && !kinds.Contains(attachment.ContentType, StringComparer.OrdinalIgnoreCase) && !kinds.Contains(normalized, StringComparer.OrdinalIgnoreCase)
                && !kinds.Contains($"{attachment.Source}.{normalized}", StringComparer.OrdinalIgnoreCase))
                violations.Add(new("weaver.context.kind_denied", "This admitted context kind is disabled by host policy.", attachment.Id));
            var sensitivity = attachment.Sensitivity == WeaverContextSensitivity.SecretRedacted ? WeaverContextSensitivity.Sensitive : attachment.Sensitivity;
            if (sensitivity > policy.MaxContextSensitivity)
                violations.Add(new("weaver.context.sensitivity_denied", "This attachment exceeds the host sensitivity ceiling.", attachment.Id));
        }
        return ValueTask.FromResult(new WeaverPolicyDecision(violations.Count == 0, violations));
    }

    public ValueTask<WeaverPolicyDecision> EvaluateCapabilityAsync(WeaverPolicy policy, string capabilityId, CancellationToken cancellationToken = default)
    {
        var denied = policy.DeniedCapabilityIds.Contains(capabilityId, StringComparer.OrdinalIgnoreCase);
        return ValueTask.FromResult(new WeaverPolicyDecision(!denied, denied ? [new("weaver.capability.denied", "This capability is disabled by host policy.", capabilityId)] : []));
    }
}
