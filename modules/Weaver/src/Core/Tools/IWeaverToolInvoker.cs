using Elsa.Weaver.Core.Policy;

namespace Elsa.Weaver.Core.Tools;

/// <summary>
/// Applies policy to a tool invocation: read-only tools run inline; mutating tools become proposals
/// (or run inline under a full-auto policy).
/// </summary>
public interface IWeaverToolInvoker
{
    Task<WeaverToolDispatch> DispatchAsync(WeaverToolInvocation invocation, WeaverPolicy policy, CancellationToken cancellationToken = default);
}
