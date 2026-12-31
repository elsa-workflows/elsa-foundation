using Elsa.AI.Core.Context;

namespace Elsa.AI.Core.Policy;

public interface IAssistantPolicyEvaluator
{
    ValueTask<AssistantPolicyDecision> EvaluateAvailabilityAsync(AssistantPolicy policy, CancellationToken cancellationToken = default);

    ValueTask<AssistantPolicyDecision> EvaluateContextAsync(AssistantPolicy policy, IReadOnlyCollection<AssistantContextAttachment> attachments, CancellationToken cancellationToken = default);

    ValueTask<AssistantPolicyDecision> EvaluateCapabilityAsync(AssistantPolicy policy, string capabilityId, CancellationToken cancellationToken = default);
}
