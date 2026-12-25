using Elsa.Weaver.Core.Policy;

namespace Elsa.Weaver.Core.Context;

public interface IWeaverContextCollector
{
    Task<WeaverResult<WeaverContextContribution>> CollectAsync(WeaverPolicy policy, WeaverContextRequest request, CancellationToken cancellationToken = default);
}
