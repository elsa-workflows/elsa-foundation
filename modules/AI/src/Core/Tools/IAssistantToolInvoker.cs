using Elsa.AI.Core.Policy;

namespace Elsa.AI.Core.Tools;

/// <summary>
/// Applies policy to a tool invocation: read-only tools run inline; mutating tools become proposals
/// (or run inline under a full-auto policy).
/// </summary>
public interface IAssistantToolInvoker
{
    Task<AssistantToolDispatch> DispatchAsync(AssistantToolInvocation invocation, AssistantPolicy policy, CancellationToken cancellationToken = default);
}
