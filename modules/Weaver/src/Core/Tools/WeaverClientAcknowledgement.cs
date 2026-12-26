using Elsa.Weaver.Core.Context;

namespace Elsa.Weaver.Core.Tools;

/// <summary>A browser observation admitted by the owning backend tool; acknowledging never executes a tool.</summary>
public sealed record WeaverClientAcknowledgement(
    WeaverClientBinding Client,
    string ApprovalDigest,
    WeaverClientOutcome Outcome,
    string Summary,
    WeaverResourceTarget? After,
    WeaverPayload? Result);

public enum WeaverClientOutcome
{
    Applied,
    Refused,
    Uncertain
}
