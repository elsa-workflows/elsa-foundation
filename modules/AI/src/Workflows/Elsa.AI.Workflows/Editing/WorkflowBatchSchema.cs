using System.Text.Json.Nodes;

namespace Elsa.AI.Workflows.Editing;

/// <summary>The input schema that providers get for <c>workflow_apply_operation_batch</c>. Every object refuses additional properties.</summary>
internal static class WorkflowBatchSchema
{
    public static string Json { get; } = Build();

    private static string Build()
    {
        JsonObject Activity(string description) => new()
        {
            ["type"] = "object", ["additionalProperties"] = false, ["minProperties"] = 1, ["maxProperties"] = 1, ["description"] = description,
            ["properties"] = new JsonObject
            {
                ["id"] = new JsonObject { ["type"] = "string", ["description"] = "The node id of an existing activity in the working draft." },
                ["ref"] = new JsonObject { ["type"] = "string", ["description"] = "The ref of an activity added earlier in this batch." },
                ["name"] = new JsonObject { ["type"] = "string", ["description"] = "An existing activity's display name. An ambiguous name is a clarification, never a guess." }
            }
        };
        JsonObject Kind(string kind) => new() { ["type"] = "string", ["const"] = kind };
        JsonObject Number() => new() { ["type"] = "number" };
        JsonObject Text(string? description = null) => description is null
            ? new JsonObject { ["type"] = "string" } : new JsonObject { ["type"] = "string", ["description"] = description };
        JsonObject OperationSchema(string kind, string description, JsonObject properties, params string[] required)
        {
            properties["kind"] = Kind(kind);
            return new()
            {
                ["type"] = "object", ["additionalProperties"] = false, ["description"] = description, ["properties"] = properties,
                ["required"] = new JsonArray(new[] { "kind" }.Concat(required).Select(name => (JsonNode)JsonValue.Create(name)!).ToArray())
            };
        }
        var operations = new JsonArray(
            OperationSchema("add", "Add a new activity from the authorized catalog into an explicit scope and slot. Its 'ref' becomes its node id.", new JsonObject
            {
                ["ref"] = Text("A new lowercase id, unique and never an existing or removed node id (pattern ^[a-z][a-z0-9-]{0,62}$)."),
                ["activityTypeKey"] = Text("The catalog entry's activityTypeKey."),
                ["version"] = Text("The catalog entry's exact version."),
                ["scopePath"] = new JsonObject { ["type"] = "array", ["items"] = Text(), ["maxItems"] = 32,
                    ["description"] = "Node ids (or earlier refs) from the root to the container, inclusive. Empty only for a root candidate." },
                ["slot"] = Text("The container's slot id, as disclosed in its 'slots'; 'root' for a root candidate."),
                ["position"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = false, ["required"] = new JsonArray("x", "y"),
                    ["properties"] = new JsonObject { ["x"] = Number(), ["y"] = Number() } }
            }, "ref", "activityTypeKey", "version", "scopePath", "slot"),
            OperationSchema("set-root", "Install a root candidate added in this batch as the root. Replacing an existing root removes everything in it.",
                new JsonObject { ["activity"] = Activity("The ref of the root candidate.") }, "activity"),
            OperationSchema("position", "Set an activity's designer position.", new JsonObject { ["activity"] = Activity("The activity to move."), ["x"] = Number(), ["y"] = Number() },
                "activity", "x", "y"),
            OperationSchema("set-property", "Set one declared input by its explicit name or reference key, to a literal or to a visible Secret Reference.", new JsonObject
            {
                ["activity"] = Activity("The activity whose input is set."),
                ["property"] = Text("The declared input's referenceKey or name. There is no default property."),
                ["value"] = new JsonObject
                {
                    ["type"] = "object", ["additionalProperties"] = false, ["minProperties"] = 1, ["maxProperties"] = 1,
                    ["properties"] = new JsonObject
                    {
                        ["literal"] = new JsonObject { ["type"] = new JsonArray("string", "number", "boolean") },
                        ["secretReference"] = new JsonObject
                        {
                            ["type"] = "object", ["additionalProperties"] = false, ["required"] = new JsonArray("name"),
                            ["properties"] = new JsonObject { ["name"] = Text(), ["typeName"] = Text(), ["scope"] = Text() }
                        }
                    }
                }
            }, "activity", "property", "value"),
            OperationSchema("update", "Update allowlisted activity fields only.", new JsonObject
            {
                ["activity"] = Activity("The activity to update."),
                ["fields"] = new JsonObject
                {
                    ["type"] = "object", ["additionalProperties"] = false, ["minProperties"] = 1,
                    ["properties"] = new JsonObject { ["displayName"] = Text(), ["description"] = Text(), ["canStartWorkflow"] = new JsonObject { ["type"] = "boolean" } }
                }
            }, "activity", "fields"),
            OperationSchema("remove", "Remove an existing activity and everything inside it. Destructive.", new JsonObject { ["activity"] = Activity("The activity to remove.") }, "activity"),
            OperationSchema("connect", "Connect two activities of the same flowchart scope.", new JsonObject
            {
                ["source"] = Activity("The source activity."), ["target"] = Activity("The target activity."),
                ["sourcePort"] = Text("The source outcome; 'Done' when omitted."), ["targetPort"] = Text()
            }, "source", "target"),
            OperationSchema("disconnect", "Remove one existing connection. Destructive.", new JsonObject
            {
                ["source"] = Activity("The source activity."), ["target"] = Activity("The target activity."), ["sourcePort"] = Text("Needed when several ports connect the pair.")
            }, "source", "target"));
        var schema = new JsonObject
        {
            ["type"] = "object", ["additionalProperties"] = false, ["required"] = new JsonArray("operations"),
            ["properties"] = new JsonObject
            {
                ["operations"] = new JsonObject
                {
                    ["type"] = "array", ["minItems"] = 1, ["maxItems"] = WorkflowBatchParser.MaxOperations, ["items"] = new JsonObject { ["anyOf"] = operations },
                    ["description"] = $"Applied in order, all together or not at all. Above {WorkflowBatchPreparation.ComplexityLimit} operations the batch is labelled high-complexity."
                }
            }
        };
        return schema.ToJsonString();
    }
}
