using System.Text.Json;

namespace Elsa.Agent.Api.ModelProviders;

/// <summary>Current authorized capabilities of one connection's model, read without inference.</summary>
internal sealed record AgentModelCapabilitiesView(JsonElement SettingsSchema, bool SupportsJsonSchema, int MaximumOutputTokens);
