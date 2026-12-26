using Elsa.AI.Core.Context;

namespace Elsa.AI.Core.Tools;

/// <summary>The result of executing one tool, fed back to the provider on the next step.</summary>
public sealed record AssistantToolResult(string ToolCallId, string ToolName, bool Succeeded, string Content, AssistantPayload? Payload = null)
{
    public AssistantEffectReceipt? Receipt { get; init; }
    /// <summary>Preparation identity stamped by the engine for current authority checks before later disclosure.</summary>
    public AssistantToolResultAccess? Access { get; init; }
}

/// <summary>Server-stamped preparation identity for later result disclosure; it grants no authority.</summary>
public sealed record AssistantToolResultAccess(string ModuleId, string ContractVersion, AssistantResourceTarget? Target)
{
    public string? DisclosureSourceId { get; init; }
    public string InvocationId { get; init; } = string.Empty;
}

/// <summary>An owning module's observed effect; local working state does not imply durable save/publish.</summary>
public sealed record AssistantEffectReceipt(
    string InvocationId,
    AssistantResourceTarget Before,
    AssistantResourceTarget After,
    AssistantEffectScope Scope,
    AssistantPayload Evidence);
