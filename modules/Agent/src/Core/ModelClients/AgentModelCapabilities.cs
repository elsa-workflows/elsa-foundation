using System.Text.Json;

namespace Elsa.Agent.Core.ModelClients;

/// <summary>Current model metadata; its fingerprint changes whenever effective support changes.</summary>
public sealed record AgentModelCapabilities(string Fingerprint, JsonElement SettingsSchema, bool SupportsJsonSchema, int MaximumOutputTokens);
