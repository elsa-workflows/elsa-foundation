namespace Elsa.Agent.Core.Sources;

public sealed record AgentRevisionPage(int Total, IReadOnlyList<AgentSourceRevision> Items);
