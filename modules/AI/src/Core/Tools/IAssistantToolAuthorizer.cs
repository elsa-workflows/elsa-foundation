using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;

namespace Elsa.AI.Core.Tools;

/// <summary>Replacement contract: current server-owned actor/tenant, permission and host-policy admission.</summary>
/// <remarks>Implementations must re-evaluate current authority; caller metadata is not a permission grant.</remarks>
public interface IAssistantToolAuthorizer
{
    Task<AssistantPolicyDecision> AuthorizeAsync(AssistantToolDescriptor tool, string actorId, string tenantId,
        AssistantResourceTarget? target, CancellationToken cancellationToken = default);
}

/// <summary>Optional owner-authority companion on the same installed tool; it adds domain checks to host authority.</summary>
/// <remarks>Invoked for advertisement and concrete execution, including reviewed operations.
/// A null target is an availability hint; a concrete preparation is checked again. Register only the tool, not a second authority registry.</remarks>
public interface IAssistantToolAuthorization
{
    ValueTask<AssistantPolicyDecision> AuthorizeAsync(string actorId, string tenantId, AssistantResourceTarget? target,
        CancellationToken cancellationToken = default);
}
