namespace Elsa.Agent.Core.Sources;

public sealed record AgentDefinitionPage(int Total, IReadOnlyList<AgentDefinitionView> Items);
