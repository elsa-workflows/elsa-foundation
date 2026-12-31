namespace Elsa.Agent.Core.Sources;

public sealed record AgentSourcePage(int Total, IReadOnlyList<AgentSourceDraft> Items);
