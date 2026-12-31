using Elsa.Primitives.Models;

namespace Elsa.Agent.JsonSchema;

internal sealed record AgentJsonMember(string Name, string Alias, CollectionKind Collection, bool Required, bool Nullable);
