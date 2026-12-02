using System.Text.Json;
using System.Text.Json.Nodes;

namespace Elsa3.Models;

/// <summary>
/// Derives the node ids an older Elsa 3 export leaves out (#6319). Elsa 3 itself never read a stored <c>nodeId</c>: on
/// load it assigned every activity the path of ids from the workflow down (elsa-core 3.x <c>ActivityNode.NodeId</c>,
/// <c>IdentityGraphService.CreateId</c>). The unsaved <c>Workflow</c> that wraps the root has no id, so it gets the
/// first free <c>Workflow{n}</c>, normally <c>Workflow1</c>; the root is then <c>Workflow1:&lt;root id&gt;</c> and each
/// activity <c>&lt;parent node id&gt;:&lt;id&gt;</c>. A parent is the activity that lists it or the activity whose
/// property embeds it (a ForEach body, a Switch case), as Elsa 3's activity visitor walked them.
/// </summary>
/// <remarks>
/// Node ids are derived only when no activity in the tree has one and every activity has an id. A tree that mixes
/// present and absent node ids is left alone, so the import still refuses the blank ones.
/// </remarks>
public static class Elsa3NodeIdentity
{
    private const string WorkflowTypeName = "Workflow";

    /// <summary>Assigns every activity under <paramref name="root"/> its Elsa 3 node id when none has one.</summary>
    /// <returns>Whether node ids were derived.</returns>
    public static bool DeriveWhenAbsent(Elsa3Activity? root)
    {
        if (root is null)
            return false;

        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (!CanDerive(root, ids))
            return false;

        Assign(root, WorkflowId(ids));
        return true;
    }

    // Elsa 3 names an activity without an id after its type and the first free counter.
    private static string WorkflowId(HashSet<string> ids)
    {
        for (var index = 1; ; index++)
        {
            var id = $"{WorkflowTypeName}{index}";
            if (!ids.Contains(id))
                return id;
        }
    }

    private static bool CanDerive(Elsa3Activity activity, HashSet<string> ids)
    {
        if (string.IsNullOrWhiteSpace(activity.Id) || !string.IsNullOrWhiteSpace(activity.NodeId))
            return false;
        ids.Add(activity.Id);

        foreach (var child in activity.Activities ?? [])
            if (child is not null && !CanDerive(child, ids))
                return false;
        foreach (var value in (activity.AdditionalProperties ?? new Dictionary<string, JsonElement>()).Values)
            if (!CanDerive(value, ids))
                return false;
        return true;
    }

    private static bool CanDerive(JsonElement value, HashSet<string> ids)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object when IsTypedValue(value):
                return true;
            case JsonValueKind.Object:
                if (IsActivity(value))
                {
                    var id = value.GetProperty("id").GetString();
                    if (string.IsNullOrWhiteSpace(id) ||
                        value.TryGetProperty("nodeId", out var nodeId) && !(nodeId.ValueKind == JsonValueKind.Null ||
                                                                            nodeId.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(nodeId.GetString())))
                        return false;
                    ids.Add(id);
                }

                foreach (var property in value.EnumerateObject())
                    if (!CanDerive(property.Value, ids))
                        return false;
                return true;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                    if (!CanDerive(item, ids))
                        return false;
                return true;
            default:
                return true;
        }
    }

    private static void Assign(Elsa3Activity activity, string parentNodeId)
    {
        activity.NodeId = $"{parentNodeId}:{activity.Id}";
        foreach (var child in activity.Activities ?? [])
            if (child is not null)
                Assign(child, activity.NodeId);

        if (activity.AdditionalProperties is null)
            return;
        foreach (var name in activity.AdditionalProperties.Keys.ToArray())
        {
            var node = JsonNode.Parse(activity.AdditionalProperties[name].GetRawText());
            if (Assign(node, activity.NodeId))
                activity.AdditionalProperties[name] = JsonSerializer.SerializeToElement(node);
        }
    }

    private static bool Assign(JsonNode? node, string parentNodeId)
    {
        switch (node)
        {
            case JsonObject value when IsTypedValue(value):
                return false;
            case JsonObject value:
                var changed = false;
                if (IsActivity(value))
                {
                    parentNodeId = $"{parentNodeId}:{(string)value["id"]!}";
                    value["nodeId"] = parentNodeId;
                    changed = true;
                }

                foreach (var property in value.ToArray())
                    changed |= Assign(property.Value, parentNodeId);
                return changed;
            case JsonArray items:
                var any = false;
                foreach (var item in items.ToArray())
                    any |= Assign(item, parentNodeId);
                return any;
            default:
                return false;
        }
    }

    // The embedded-activity shape of Elsa3ActivityTree without the node id this derives: a string type and id and a
    // numeric version. A typed value (a literal, an expression or a memory reference) holds data, never an activity.
    private static bool IsActivity(JsonElement value) =>
        value.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
        value.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String &&
        value.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number;

    private static bool IsActivity(JsonObject value) =>
        value["type"] is JsonValue type && type.GetValueKind() == JsonValueKind.String &&
        value["id"] is JsonValue id && id.GetValueKind() == JsonValueKind.String &&
        value["version"] is JsonValue version && version.GetValueKind() == JsonValueKind.Number;

    private static bool IsTypedValue(JsonElement value) =>
        value.TryGetProperty("expression", out _) || value.TryGetProperty("memoryReference", out _);

    private static bool IsTypedValue(JsonObject value) =>
        value.ContainsKey("expression") || value.ContainsKey("memoryReference");
}
