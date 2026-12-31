using System.Text.Json;
using Elsa.Primitives.Models;

namespace Elsa.Agent.Core.Sources;

/// <summary>Agent-owned member contract; activity ports and model schemas are derived later.</summary>
public sealed record AgentSourceMember(string Key, string Name, TypeReference Type, bool Required = false, bool AllowNull = false, JsonElement? Default = null, JsonElement? Constraints = null);
