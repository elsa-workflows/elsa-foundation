using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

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
internal static class Elsa3NodeIdentity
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

    // listed: an item of an embedded activity's activities, which the model reads as an activity whatever its shape.
    private static bool CanDerive(JsonElement value, HashSet<string> ids, bool listed = false)
    {
        if (value.ValueKind == JsonValueKind.Array)
            return value.EnumerateArray().All(item => CanDerive(item, ids));
        if (value.ValueKind != JsonValueKind.Object)
            return true;

        // As the tree walk reads it: an activity first, then a typed value, which holds data and never an activity.
        if (listed || IsActivity(value))
        {
            var id = value.TryGetProperty("id", out var written) && written.ValueKind == JsonValueKind.String ? written.GetString() : null;
            if (string.IsNullOrWhiteSpace(id) || HasNodeId(value))
                return false;
            ids.Add(id);
            foreach (var property in value.EnumerateObject())
            {
                if (IsModelled(property))
                    continue;
                if (IsListedActivities(property)
                        ? !property.Value.EnumerateArray().All(item => CanDerive(item, ids, listed: true))
                        : !CanDerive(property.Value, ids))
                    return false;
            }

            return true;
        }

        if (IsTypedValue(value))
            return true;

        // An embedded activity whose id is null or missing: no node id can be derived for it, so none is derived at all.
        if (value.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
            value.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number &&
            (!value.TryGetProperty("id", out var missing) || missing.ValueKind == JsonValueKind.Null))
            return false;

        foreach (var property in value.EnumerateObject())
            if (!CanDerive(property.Value, ids))
                return false;
        return true;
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
            var value = activity.AdditionalProperties[name];
            if (!EmbedsActivity(value))
                continue;

            // Only the node ids are added: everything else is copied as the export wrote it, a repeated property name
            // and the text of every value included.
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
                Write(value, writer, activity.NodeId);
            using var document = JsonDocument.Parse(buffer.WrittenMemory);
            activity.AdditionalProperties[name] = document.RootElement.Clone();
        }
    }

    private static bool EmbedsActivity(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.Object when IsActivity(value) => true,
            JsonValueKind.Object when IsTypedValue(value) => false,
            JsonValueKind.Object => value.EnumerateObject().Any(property => EmbedsActivity(property.Value)),
            JsonValueKind.Array => value.EnumerateArray().Any(EmbedsActivity),
            _ => false
        };

    private static void Write(JsonElement value, Utf8JsonWriter writer, string parentNodeId, bool listed = false)
    {
        var isActivity = value.ValueKind == JsonValueKind.Object && (listed || IsActivity(value));
        if (!isActivity && !EmbedsActivity(value))
        {
            writer.WriteRawValue(value.GetRawText(), skipInputValidation: true);
            return;
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            writer.WriteStartArray();
            foreach (var item in value.EnumerateArray())
                Write(item, writer, parentNodeId);
            writer.WriteEndArray();
            return;
        }

        writer.WriteStartObject();
        if (isActivity)
        {
            parentNodeId = $"{parentNodeId}:{value.GetProperty("id").GetString()}";
            writer.WriteString("nodeId", parentNodeId);
        }

        foreach (var property in value.EnumerateObject())
        {
            // Only a null or blank node id reaches here; the derived one replaces it.
            if (isActivity && property.NameEquals("nodeId"))
                continue;
            writer.WritePropertyName(property.Name);
            if (isActivity && IsModelled(property))
            {
                writer.WriteRawValue(property.Value.GetRawText(), skipInputValidation: true);
            }
            else if (isActivity && IsListedActivities(property))
            {
                writer.WriteStartArray();
                foreach (var item in property.Value.EnumerateArray())
                    Write(item, writer, parentNodeId, listed: true);
                writer.WriteEndArray();
            }
            else
            {
                Write(property.Value, writer, parentNodeId);
            }
        }

        writer.WriteEndObject();
    }

    private static bool IsListedActivities(JsonProperty property) =>
        property.NameEquals("activities") && property.Value.ValueKind == JsonValueKind.Array;

    // The members of an embedded activity that hold no child activity, as on a listed one: the tree walk reads its
    // listed activities and its other properties only.
    private static bool IsModelled(JsonProperty property) =>
        property.NameEquals("customProperties") || property.NameEquals("metadata") || property.NameEquals("connections");

    private static bool HasNodeId(JsonElement activity) =>
        activity.TryGetProperty("nodeId", out var nodeId) &&
        !(nodeId.ValueKind == JsonValueKind.Null || nodeId.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(nodeId.GetString()));

    // The embedded-activity shape of Elsa3ActivityTree without the node id this derives: a string type and id and a
    // numeric version. A typed value (a literal, an expression or a memory reference) holds data, never an activity.
    private static bool IsActivity(JsonElement value) =>
        value.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
        value.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String &&
        value.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number;

    private static bool IsTypedValue(JsonElement value) =>
        value.TryGetProperty("expression", out _) || value.TryGetProperty("memoryReference", out _);
}
