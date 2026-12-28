using System.Text.Json;
using System.Text.Json.Nodes;

namespace Elsa.Workflows.Engine.Model;

/// <summary>The input of a trigger activity that says whether it may start a run where one begins, or only waits there.</summary>
internal static class StartOption
{
    public const string Input = "CanStartWorkflow";

    /// <summary>Whether <paramref name="node"/> may start a run: false only for a literal false.</summary>
    public static bool CanStart(Node node) =>
        !(node.Inputs.GetValueOrDefault(Input) is LiteralBinding { Value: JsonValue value } && value.GetValueKind() == JsonValueKind.False);
}
