namespace Elsa.AI.Core.Policy;

/// <summary>
/// Preview: the owning session store refused an insertion because the session policy revision moved after
/// the delivery was authorized. Nothing was inserted; the caller may re-authorize under the current policy.
/// </summary>
public sealed class AssistantSessionPolicyChangedException(string sessionId, long expectedRevision, long currentRevision)
    : InvalidOperationException("The session policy changed after this delivery was authorized.")
{
    public const string Code = "assistant.message.policy_changed";
    public string SessionId { get; } = sessionId;
    public long ExpectedRevision { get; } = expectedRevision;
    public long CurrentRevision { get; } = currentRevision;
}
