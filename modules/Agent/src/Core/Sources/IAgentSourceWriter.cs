namespace Elsa.Agent.Core.Sources;

/// <summary>Replacement contract: one selected source backend per shell, paired with IAgentSourceReader. Typed capture is not executable publication.</summary>
public interface IAgentSourceWriter
{
    Task<AgentSourceDraft> CreateAsync(string agentId, string draftId, string name, AgentSourceContent content, CancellationToken cancellationToken = default);
    Task<AgentSourceDraft> ForkAsync(string agentId, string draftId, string snapshotId, string newAgentId, string newDraftId, string name, CancellationToken cancellationToken = default);
    Task<AgentSourceDraft> SaveAsync(string agentId, string draftId, long expectedRevision, string name, AgentSourceContent content, CancellationToken cancellationToken = default);
    Task<AgentSourceRevision> CaptureAsync(string agentId, string draftId, long expectedRevision, string operationId, CancellationToken cancellationToken = default);
    Task DiscardAsync(string agentId, string draftId, long expectedRevision, CancellationToken cancellationToken = default);
}
