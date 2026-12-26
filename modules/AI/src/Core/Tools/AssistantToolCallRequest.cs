namespace Elsa.AI.Core.Tools;

/// <summary>Payload for <see cref="Turns.AssistantStreamEventKind.ToolCallRequested"/>: the provider asks the orchestrator to run a tool.</summary>
public sealed record AssistantToolCallRequest(string ToolCallId, string ToolName, string Arguments, AssistantRisk Risk, bool RequiresApproval);

/// <summary>Payload for <see cref="Turns.AssistantStreamEventKind.ToolCallStarted"/> / <see cref="Turns.AssistantStreamEventKind.ToolCallCompleted"/>.</summary>
public sealed record AssistantToolCallOutcome(string ToolCallId, string ToolName, bool Succeeded, string Summary, object? Result = null);

public sealed record AssistantToolApprovalResult(
    bool Accepted,
    string Message);
