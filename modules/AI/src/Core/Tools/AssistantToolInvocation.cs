using Elsa.AI.Core.Context;
using Elsa.AI.Core.Proposals;

namespace Elsa.AI.Core.Tools;

/// <summary>A concrete request to run a tool, produced by the orchestrator from a provider tool call.</summary>
public sealed record AssistantToolInvocation(
    string ToolCallId,
    string ToolName,
    string SessionId,
    string ActorId,
    IReadOnlyDictionary<string, object?> Arguments,
    IReadOnlyCollection<AssistantContextAttachment> Context)
{
    public string TurnId { get; init; } = string.Empty;
    public string TenantId { get; init; } = string.Empty;
    public AssistantClientBinding? Client { get; init; }
    public bool AllowMutations { get; init; } = true;
}

/// <summary>The result of <see cref="IAssistantToolInvoker.DispatchAsync"/>.</summary>
public sealed record AssistantToolDispatch(
    AssistantToolDispatchOutcome Outcome,
    AssistantToolResult? Result,
    AssistantActionProposal? Proposal,
    AssistantError? Error)
{
    public static AssistantToolDispatch Executed(AssistantToolResult result) => new(AssistantToolDispatchOutcome.Executed, result, null, null);

    public static AssistantToolDispatch Proposed(AssistantActionProposal proposal) => new(AssistantToolDispatchOutcome.ProposalCreated, null, proposal, null);

    public static AssistantToolDispatch Denied(AssistantError error) => new(AssistantToolDispatchOutcome.Denied, null, null, error);
}

/// <summary>The outcome of dispatching a tool invocation through the policy-aware invoker.</summary>
public enum AssistantToolDispatchOutcome
{
    Executed,
    ProposalCreated,
    Denied
}
