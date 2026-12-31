namespace Elsa.Agent.JsonSchema;

/// <summary>A schema that is ready for use, or the reasons why it is refused.</summary>
internal sealed record AgentSchemaPreparation(PreparedAgentSchema? Schema, IReadOnlyList<AgentSchemaProblem> Problems);
