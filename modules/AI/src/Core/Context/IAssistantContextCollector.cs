using Elsa.AI.Core.Policy;

namespace Elsa.AI.Core.Context;

public interface IAssistantContextCollector
{
    Task<AssistantResult<AssistantContextContribution>> CollectAsync(AssistantPolicy policy, AssistantContextRequest request, CancellationToken cancellationToken = default);
}
