namespace Elsa.Agent.Api.ModelProviders;

/// <summary>The logical model reference a manifest would save.</summary>
internal sealed record AgentModelCapabilitiesRequest(string ProviderKey, string ConnectionName, string ModelId);
