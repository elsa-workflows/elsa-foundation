namespace Elsa.Agent.Core;

/// <summary>A logical operational connection name, resolved and authorized in the owning execution scope.</summary>
public sealed record AgentModelReference(string ProviderKey, string ConnectionName, string ModelId);
