using Elsa.Weaver.Core.Context;

namespace Elsa.Weaver.Core.Policy;

public interface IWeaverPolicyEvaluator
{
    ValueTask<WeaverPolicyDecision> EvaluateAvailabilityAsync(WeaverPolicy policy, CancellationToken cancellationToken = default);

    ValueTask<WeaverPolicyDecision> EvaluateContextAsync(WeaverPolicy policy, IReadOnlyCollection<WeaverContextAttachment> attachments, CancellationToken cancellationToken = default);

    ValueTask<WeaverPolicyDecision> EvaluateCapabilityAsync(WeaverPolicy policy, string capabilityId, CancellationToken cancellationToken = default);
}
