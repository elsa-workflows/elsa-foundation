namespace Elsa.Agent.Core.Sources;

/// <summary>The working copy of an agent.</summary>
public sealed record AgentSourceDraft(string AgentId, string DraftId, string Name, long Revision, AgentSourceContent Content);
