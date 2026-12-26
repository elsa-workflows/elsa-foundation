namespace Elsa.AI.Core.Turns;

public sealed record AssistantStreamEvent(
    string Id,
    AssistantStreamEventKind Kind,
    string? Content,
    string? ProposalId,
    AssistantError? Error,
    DateTimeOffset CreatedAt,
    AssistantResultKind? ResultKind = null,
    object? Payload = null);

public enum AssistantStreamEventKind
{
    Started,
    MessageDelta,
    ToolApprovalRequested,
    ProposalCreated,
    Completed,
    Error,
    ClarificationRequested,
    ContributedResult,
    StepStarted,
    StepCompleted,
    ToolCallRequested,
    ToolCallStarted,
    ToolCallCompleted,
    PlanUpdated,
    Progress,
    TurnCancelled,
    ContextAdmitted
}

public enum AssistantResultKind
{
    Message,
    Clarification,
    ModuleResult,
    Proposal,
    Error
}

/// <summary>Payload for the turn-level <see cref="AssistantStreamEventKind.Started"/> and <see cref="AssistantStreamEventKind.TurnCancelled"/> events. Carries the turn id used to cancel the turn.</summary>
public sealed record AssistantTurnStarted(string TurnId, int MaxSteps);

/// <summary>Payload for <see cref="AssistantStreamEventKind.StepStarted"/> / <see cref="AssistantStreamEventKind.StepCompleted"/>.</summary>
public sealed record AssistantStepDescriptor(int StepIndex, int MaxSteps);

/// <summary>A single entry in the assistant's working plan.</summary>
public sealed record AssistantPlanStep(string Id, string Title, string Status);

/// <summary>Payload for <see cref="AssistantStreamEventKind.PlanUpdated"/>.</summary>
public sealed record AssistantPlanUpdate(IReadOnlyCollection<AssistantPlanStep> Steps);
