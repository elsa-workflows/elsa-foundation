namespace Elsa.Agent.Core.Sources;

/// <summary>An immutable snapshot of an agent's source.</summary>
public sealed record AgentSourceRevision(string Id, string OperationId, long Revision, string Fingerprint, AgentSourceContent Content)
{
    public string SourceCopyId { get; init; } = "";
}
