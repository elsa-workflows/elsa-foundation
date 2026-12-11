using System.Text.Json;
using Elsa3.Migration.Tooling.Report;
using Elsa3.Models;

namespace Elsa3.Migration.Tooling;

/// <summary>
/// Lists the workflows that converted definitions dispatch or execute but the export does not hold (spec 1237 FR-018
/// item 5). They are Take into account, not refusals: the target may already live in the Elsa 4 host.
/// </summary>
internal static class MissingTargetDetector
{
    // The activities that start another workflow by its definition id, as the collection analyzer names them (spec 246).
    private static readonly HashSet<string> DispatchTypes = new(StringComparer.Ordinal)
    {
        "Elsa.DispatchWorkflow",
        "Elsa.ExecuteWorkflow",
        "Elsa.BulkDispatchWorkflows"
    };

    /// <param name="converted">The definitions that convert.</param>
    /// <param name="exported">Every definition in the export, selected or not.</param>
    public static IReadOnlyList<ReportMissingTarget> Detect(IEnumerable<Elsa3WorkflowDefinition> converted, IEnumerable<Elsa3WorkflowDefinition> exported)
    {
        var known = exported.Select(definition => definition.DefinitionId).ToHashSet(StringComparer.Ordinal);
        var missing = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);

        foreach (var definition in converted)
        {
            foreach (var activity in Enumerate(definition.Root))
            {
                if (activity.Type is null || !DispatchTypes.Contains(activity.Type) || ReadLiteral(activity.AdditionalProperties, "workflowDefinitionId") is not { Length: > 0 } target || known.Contains(target))
                    continue;

                if (!missing.TryGetValue(target, out var referencedBy))
                    missing[target] = referencedBy = new SortedSet<string>(StringComparer.Ordinal);
                referencedBy.Add(definition.DefinitionId);
            }
        }

        return missing.Select(entry => new ReportMissingTarget(entry.Key, [.. entry.Value])).ToArray();
    }

    /// <summary>
    /// The steps of converted definitions whose workflow to start is chosen by an expression (spec 1255 FR-020). The
    /// export cannot show which workflow such a step starts, so it cannot be listed as missing; the step is named instead.
    /// </summary>
    public static IReadOnlyList<ReportComputedTarget> ComputedTargets(IEnumerable<Elsa3WorkflowDefinition> converted) =>
        (from definition in converted
         from activity in Enumerate(definition.Root)
         where activity.Type is not null && DispatchTypes.Contains(activity.Type) && IsExpression(activity.AdditionalProperties, "workflowDefinitionId")
         let nodeId = !string.IsNullOrWhiteSpace(activity.NodeId) ? activity.NodeId : activity.Id
         where !string.IsNullOrWhiteSpace(nodeId)
         select new ReportComputedTarget(definition.DefinitionId, nodeId)).ToArray();

    /// <summary>Every activity of <paramref name="definition"/> that starts a workflow by a literal definition id: its node id and that id.</summary>
    public static IEnumerable<(string NodeId, string Target)> LiteralTargets(Elsa3WorkflowDefinition definition) =>
        from activity in Enumerate(definition.Root)
        where activity.Type is not null && DispatchTypes.Contains(activity.Type)
        let target = ReadLiteral(activity.AdditionalProperties, "workflowDefinitionId")?.Trim()
        let nodeId = !string.IsNullOrWhiteSpace(activity.NodeId) ? activity.NodeId : activity.Id
        where target is { Length: > 0 } && !string.IsNullOrWhiteSpace(nodeId)
        select (nodeId, target);

    /// <summary>The literal value of <paramref name="member"/> on the activity with node id <paramref name="nodeId"/>, or null.</summary>
    public static string? LiteralMember(Elsa3WorkflowDefinition definition, string nodeId, string member) =>
        Enumerate(definition.Root)
            .Where(activity => StringComparer.Ordinal.Equals(!string.IsNullOrWhiteSpace(activity.NodeId) ? activity.NodeId : activity.Id, nodeId))
            .Select(activity => ReadLiteral(activity.AdditionalProperties, member))
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    // Every activity, including those a container's properties embed (a ForEach body, Switch cases, #6309).
    private static IEnumerable<Elsa3Activity> Enumerate(Elsa3Activity? root) =>
        Elsa3ActivityTree.Enumerate(root, Elsa.Serialization.Core.JsonBaseline.Options).Select(entry => entry.Activity);

    // An input whose expression is in a language, with a script that is not blank. Its text is never read out.
    private static bool IsExpression(IDictionary<string, JsonElement>? properties, string name) =>
        properties is not null && properties.TryGetValue(name, out var value) &&
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty("expression", out var expression) && expression.ValueKind == JsonValueKind.Object &&
        expression.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
        !string.Equals(type.GetString(), "Literal", StringComparison.OrdinalIgnoreCase) &&
        expression.TryGetProperty("value", out var script) &&
        (script.ValueKind != JsonValueKind.String || !string.IsNullOrWhiteSpace(script.GetString())) &&
        script.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);

    /// <summary>
    /// A literal definition id only: a plain string, or an input whose expression is a <c>Literal</c>. An id computed by
    /// a script is no identity the report may name, so it is not listed.
    /// </summary>
    private static string? ReadLiteral(IDictionary<string, JsonElement>? properties, string name)
    {
        if (properties is null || !properties.TryGetValue(name, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.String)
            return value.GetString();
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("expression", out var expression) || expression.ValueKind != JsonValueKind.Object)
            return null;
        var isLiteral = expression.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
                        && string.Equals(type.GetString(), "Literal", StringComparison.OrdinalIgnoreCase);
        return isLiteral && expression.TryGetProperty("value", out var literal) && literal.ValueKind == JsonValueKind.String ? literal.GetString() : null;
    }
}
