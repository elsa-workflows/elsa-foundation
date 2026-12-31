using Elsa.Agent.JsonSchema;

namespace Elsa.Agent.Design;

/// <summary>The schemas of an agent's inputs and result, or the problems that prevent them.</summary>
internal sealed record AgentSchemaCompilation(
    PreparedAgentSchema? Inputs,
    PreparedAgentSchema? Result,
    IReadOnlyList<AgentSchemaProblem> Problems);
