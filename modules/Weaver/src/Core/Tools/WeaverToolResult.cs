using Elsa.Weaver.Core.Context;

namespace Elsa.Weaver.Core.Tools;

/// <summary>The result of executing one tool, fed back to the provider on the next step.</summary>
public sealed record WeaverToolResult(string ToolCallId, string ToolName, bool Succeeded, string Content, WeaverPayload? Payload = null)
{
    public WeaverEffectReceipt? Receipt { get; init; }
    /// <summary>Preparation identity stamped by the engine for current authority checks before later disclosure.</summary>
    public WeaverToolResultAccess? Access { get; init; }
}

/// <summary>Server-stamped preparation identity for later result disclosure; it grants no authority.</summary>
public sealed record WeaverToolResultAccess(string ModuleId, string ContractVersion, WeaverResourceTarget? Target)
{
    public string? DisclosureSourceId { get; init; }
    public string InvocationId { get; init; } = string.Empty;
}

/// <summary>An owning module's observed effect; local working state does not imply durable save/publish.</summary>
public sealed record WeaverEffectReceipt(
    string InvocationId,
    WeaverResourceTarget Before,
    WeaverResourceTarget After,
    WeaverEffectScope Scope,
    WeaverPayload Evidence);
