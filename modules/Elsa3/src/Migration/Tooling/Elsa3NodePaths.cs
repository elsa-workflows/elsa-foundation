using Elsa3.Models;

namespace Elsa3.Migration.Tooling;

/// <summary>
/// The path of every activity in an Elsa 3 definition by its node id, written as the converter writes a finding's path
/// (<c>$.root.activities[2].body</c>). An Elsa 4 refusal names a node by its id, which the conversion keeps from Elsa 3.
/// </summary>
internal static class Elsa3NodePaths
{
    public static IReadOnlyDictionary<string, string> Of(Elsa3WorkflowDefinition definition)
    {
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (activity, pointer, _) in Elsa3ActivityTree.Enumerate(definition.Root, Elsa.Serialization.Core.JsonBaseline.Options))
        {
            var nodeId = !string.IsNullOrWhiteSpace(activity.NodeId) ? activity.NodeId : activity.Id;
            if (!string.IsNullOrWhiteSpace(nodeId))
                paths.TryAdd(nodeId, JsonPath(pointer));
        }

        return paths;
    }

    private static string JsonPath(string pointer) =>
        "$" + string.Concat(pointer.Split('/').Skip(1).Select(segment =>
            segment.Length > 0 && segment.All(char.IsAsciiDigit) ? $"[{segment}]" : Member(segment)));

    /// <summary>The part of a path that names a member: <c>.body</c>, or <c>['my body']</c> when the name is no identifier.</summary>
    internal static string Member(string segment) =>
        segment.Length > 0 && (char.IsLetter(segment[0]) || segment[0] is '_' or '$') && segment.Skip(1).All(character => char.IsLetterOrDigit(character) || character is '_' or '$') ? $".{segment}"
        : $"['{segment.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal)}']";
}
