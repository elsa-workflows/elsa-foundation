namespace Elsa.Weaver.Core.Tools;

/// <summary>Payload for <see cref="WeaverStreamEventKind.ToolCallRequested"/>: the provider asks the orchestrator to run a tool.</summary>
public sealed record WeaverToolCallRequest(string ToolCallId, string ToolName, string Arguments, WeaverRisk Risk, bool RequiresApproval);

/// <summary>Payload for <see cref="WeaverStreamEventKind.ToolCallStarted"/> / <see cref="WeaverStreamEventKind.ToolCallCompleted"/>.</summary>
public sealed record WeaverToolCallOutcome(string ToolCallId, string ToolName, bool Succeeded, string Summary, object? Result = null);

public sealed record WeaverToolApprovalResult(
    bool Accepted,
    string Message);
