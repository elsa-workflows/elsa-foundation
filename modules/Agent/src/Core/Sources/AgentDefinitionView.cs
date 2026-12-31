namespace Elsa.Agent.Core.Sources;

/// <summary>Source identity with its active draft or a retained history reference; no authored content is projected.</summary>
public sealed record AgentDefinitionView(string AgentId, string Name, string SourceCopyId, string? DraftId, long? Revision);
