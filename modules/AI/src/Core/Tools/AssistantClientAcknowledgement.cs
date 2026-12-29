using Elsa.AI.Core.Context;

namespace Elsa.AI.Core.Tools;

/// <summary>A browser observation admitted by the owning backend tool; acknowledging never executes a tool.</summary>
public sealed record AssistantClientAcknowledgement(
    AssistantClientBinding Client,
    string ApprovalDigest,
    AssistantClientOutcome Outcome,
    string Summary,
    AssistantResourceTarget? After,
    AssistantPayload? Result);

public enum AssistantClientOutcome
{
    Applied,
    Refused,
    Uncertain
}
