using System.Text.Json;

namespace Elsa.Agent.Core.Sources;

/// <summary>Typed authored source, independent of activity Design DTOs and runtime SDK objects.</summary>
public sealed record AgentSourceContent(string Instructions, AgentModelReference Model,
    IReadOnlyList<AgentSourceMember> Inputs, IReadOnlyList<AgentSourceMember> Results,
    JsonElement Settings, AgentTurnLimits Limits, bool AllowContinuity = false);
