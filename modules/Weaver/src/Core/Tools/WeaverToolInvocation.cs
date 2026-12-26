using Elsa.Weaver.Core.Context;
using Elsa.Weaver.Core.Proposals;

namespace Elsa.Weaver.Core.Tools;

/// <summary>A concrete request to run a tool, produced by the orchestrator from a provider tool call.</summary>
public sealed record WeaverToolInvocation(
    string ToolCallId,
    string ToolName,
    string SessionId,
    string ActorId,
    IReadOnlyDictionary<string, object?> Arguments,
    IReadOnlyCollection<WeaverContextAttachment> Context)
{
    public string TurnId { get; init; } = string.Empty;
    public string TenantId { get; init; } = string.Empty;
    public WeaverClientBinding? Client { get; init; }
    public bool AllowMutations { get; init; } = true;
}

/// <summary>The result of <see cref="IWeaverToolInvoker.DispatchAsync"/>.</summary>
public sealed record WeaverToolDispatch(
    WeaverToolDispatchOutcome Outcome,
    WeaverToolResult? Result,
    WeaverActionProposal? Proposal,
    WeaverError? Error)
{
    public static WeaverToolDispatch Executed(WeaverToolResult result) => new(WeaverToolDispatchOutcome.Executed, result, null, null);

    public static WeaverToolDispatch Proposed(WeaverActionProposal proposal) => new(WeaverToolDispatchOutcome.ProposalCreated, null, proposal, null);

    public static WeaverToolDispatch Denied(WeaverError error) => new(WeaverToolDispatchOutcome.Denied, null, null, error);
}

/// <summary>The outcome of dispatching a tool invocation through the policy-aware invoker.</summary>
public enum WeaverToolDispatchOutcome
{
    Executed,
    ProposalCreated,
    Denied
}
