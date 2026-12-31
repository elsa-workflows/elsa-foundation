namespace Elsa.Agent.JsonSchema;

internal static class AgentJsonPath
{
    /// <summary>Adds a member to a path, escaped as in a JSON Pointer.</summary>
    public static string Append(string parent, string member) =>
        parent + "/" + member.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
}
