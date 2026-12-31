namespace Elsa.Agent.JsonSchema;

internal sealed class AgentSchemaException(string path, string code, string message) : Exception(message)
{
    public string Path { get; } = path;
    public string Code { get; } = code;
}
