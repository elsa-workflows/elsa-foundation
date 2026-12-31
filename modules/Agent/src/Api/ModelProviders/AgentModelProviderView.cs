namespace Elsa.Agent.Api.ModelProviders;

/// <summary>One registered model provider and the operational connection type its connections use.</summary>
internal sealed record AgentModelProviderView(string ProviderKey, string ConnectionTypeName, string DisplayName);
