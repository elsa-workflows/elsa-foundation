using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;

namespace Elsa.AI.Policy;

internal sealed class DefaultAssistantPolicyEvaluator : IAssistantPolicyEvaluator
{
    public ValueTask<AssistantPolicyDecision> EvaluateAvailabilityAsync(AssistantPolicy policy, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(new AssistantPolicyDecision(policy.Enabled, policy.Enabled ? [] : [new("assistant.disabled", "Assistant features are disabled by host policy.")]));

    public ValueTask<AssistantPolicyDecision> EvaluateContextAsync(AssistantPolicy policy, IReadOnlyCollection<AssistantContextAttachment> attachments, CancellationToken cancellationToken = default)
    {
        var violations = new List<AssistantViolation>();
        foreach (var attachment in attachments)
        {
            var kinds = policy.AllowedContextKinds;
            var normalized = attachment.ContentType.Replace('-', '.');
            if (!kinds.Contains("*", StringComparer.Ordinal) && !kinds.Contains(attachment.Source, StringComparer.OrdinalIgnoreCase)
                && !kinds.Contains(attachment.ContentType, StringComparer.OrdinalIgnoreCase) && !kinds.Contains(normalized, StringComparer.OrdinalIgnoreCase)
                && !kinds.Contains($"{attachment.Source}.{normalized}", StringComparer.OrdinalIgnoreCase))
                violations.Add(new("assistant.context.kind_denied", "This admitted context kind is disabled by host policy.", attachment.Id));
            var sensitivity = attachment.Sensitivity == AssistantContextSensitivity.SecretRedacted ? AssistantContextSensitivity.Sensitive : attachment.Sensitivity;
            if (sensitivity > policy.MaxContextSensitivity)
                violations.Add(new("assistant.context.sensitivity_denied", "This attachment exceeds the host sensitivity ceiling.", attachment.Id));
        }
        return ValueTask.FromResult(new AssistantPolicyDecision(violations.Count == 0, violations));
    }

    public ValueTask<AssistantPolicyDecision> EvaluateCapabilityAsync(AssistantPolicy policy, string capabilityId, CancellationToken cancellationToken = default)
    {
        var denied = policy.DeniedCapabilityIds.Contains(capabilityId, StringComparer.OrdinalIgnoreCase);
        return ValueTask.FromResult(new AssistantPolicyDecision(!denied, denied ? [new("assistant.capability.denied", "This capability is disabled by host policy.", capabilityId)] : []));
    }
}
