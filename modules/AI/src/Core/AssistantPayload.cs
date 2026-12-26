using System.Text.Json;

namespace Elsa.AI.Core;

/// <summary>A module-defined JSON payload. Shared orchestration and providers preserve its meaning opaquely.</summary>
public sealed record AssistantPayload(string TypeId, string SchemaVersion, JsonElement Data);
