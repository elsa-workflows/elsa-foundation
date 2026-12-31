namespace Elsa.Agent.Core;

/// <summary>Published upper bounds. Invocation controls may only restrict them further.</summary>
public sealed record AgentTurnLimits(int MaximumModelCalls = 8, int TimeoutMilliseconds = 300_000, int? MaximumOutputTokens = null);
