namespace Elsa.Weaver.Core.Turns;

public sealed record WeaverStreamEvent(
    string Id,
    WeaverStreamEventKind Kind,
    string? Content,
    string? ProposalId,
    WeaverError? Error,
    DateTimeOffset CreatedAt,
    WeaverResultKind? ResultKind = null,
    object? Payload = null);

public enum WeaverStreamEventKind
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

public enum WeaverResultKind
{
    Message,
    Clarification,
    ModuleResult,
    Proposal,
    Error
}

/// <summary>Payload for the turn-level <see cref="WeaverStreamEventKind.Started"/> and <see cref="WeaverStreamEventKind.TurnCancelled"/> events. Carries the turn id used to cancel the turn.</summary>
public sealed record WeaverTurnStarted(string TurnId, int MaxSteps);

/// <summary>Payload for <see cref="WeaverStreamEventKind.StepStarted"/> / <see cref="WeaverStreamEventKind.StepCompleted"/>.</summary>
public sealed record WeaverStepDescriptor(int StepIndex, int MaxSteps);

/// <summary>A single entry in Weaver's working plan.</summary>
public sealed record WeaverPlanStep(string Id, string Title, string Status);

/// <summary>Payload for <see cref="WeaverStreamEventKind.PlanUpdated"/>.</summary>
public sealed record WeaverPlanUpdate(IReadOnlyCollection<WeaverPlanStep> Steps);
