using Elsa.AI.Core.Tools;
namespace Elsa.AI.Core.Context;

/// <summary>
/// Server-retained evidence offered to its original installed source before another provider disclosure.
/// A successful contribution authorizes the supplied historical evidence and results unchanged;
/// returned attachments are the permitted projection for the current turn. Required diagnostics deny provider entry.
/// </summary>
public sealed record AssistantContextDisclosureRequest(
    string SessionId,
    IReadOnlyCollection<AssistantContextAttachment> Context,
    IReadOnlyList<AssistantToolResult> Results,
    bool IsReceiptContinuation)
{
    /// <summary>Historical transcript admission checks disclosure authority without treating old snapshots as fresh reads.</summary>
    public bool IsHistorical { get; init; }
}
