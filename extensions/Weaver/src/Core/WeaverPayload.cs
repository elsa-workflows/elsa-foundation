using System.Text.Json;

namespace Elsa.Weaver.Core;

/// <summary>A module-defined JSON payload. Shared orchestration and providers preserve its meaning opaquely.</summary>
public sealed record WeaverPayload(string TypeId, string SchemaVersion, JsonElement Data);
