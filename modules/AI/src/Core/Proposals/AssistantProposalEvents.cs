using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Providers;

namespace Elsa.AI.Core.Proposals;

/// <summary>The audit records of proposals and the outcomes they name.</summary>
internal static class AssistantProposalEvents
{
    public static readonly IReadOnlyDictionary<string, string> PreDispatchExpiry = new Dictionary<string, string> { ["dispatch"] = "none", ["effect"] = "none" };
    public static readonly IReadOnlyDictionary<string, string> PendingClientDeadline = new Dictionary<string, string>
        { ["dispatch"] = "client", ["effect"] = "possible", ["deadline"] = "pending-client" };
    public static readonly IReadOnlyDictionary<string, string> PendingClientWithdrawn = new Dictionary<string, string> { ["dispatch"] = "client", ["effect"] = "possible" };
    public static readonly IReadOnlyDictionary<string, string> Recovered = new Dictionary<string, string>
        { [AssistantProposalRecovery.SettledBy] = AssistantProposalRecovery.Recovery };

    /// <summary>Every proposal record correlates the session, proposal, prepared invocation, turn and tool call.</summary>
    public static AssistantAuditEvent Create(AssistantActionProposal proposal, AssistantAuditEventKind kind, string? actorId, string summary, DateTimeOffset now,
        IReadOnlyDictionary<string, string>? outcome = null)
    {
        var metadata = new Dictionary<string, string>
        {
            ["proposalId"] = proposal.Id, ["invocationId"] = proposal.PreparedInvocation?.InvocationId ?? string.Empty,
            ["status"] = proposal.Status.ToString()
        };
        if (proposal.PreparedInvocation is { } prepared)
        {
            metadata["turnId"] = prepared.TurnId;
            metadata["toolCallId"] = prepared.ToolCallId;
        }
        foreach (var (key, value) in outcome ?? new Dictionary<string, string>())
            metadata[key] = value;
        return new(AssistantProviderPrimitives.NewId(), kind, proposal.SessionId, actorId, summary, now, metadata);
    }
}
