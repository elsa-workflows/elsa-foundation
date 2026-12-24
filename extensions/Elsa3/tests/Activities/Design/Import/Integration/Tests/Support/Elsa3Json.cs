using System.Text.Json.Nodes;

namespace Elsa3.Activities.Design.Import.Integration.Tests.Support;

/// <summary>Builds the JSON of an Elsa 3 workflow export.</summary>
internal static class Elsa3Json
{
    /// <summary>A workflow definition <paramref name="id"/>, exported as version <c>{id}-v1</c>.</summary>
    public static JsonObject Workflow(string id, JsonObject root, params JsonNode[] variables)
    {
        var source = JsonNode.Parse(Elsa3ImportHost.Collection("flow-switch-match-any"))!.AsArray()[0]!.DeepClone().AsObject();
        source["id"] = $"{id}-v1";
        source["definitionId"] = id;
        source["name"] = id;
        source["variables"] = new JsonArray(variables);
        source["root"] = root;
        return source;
    }

    public static JsonObject Activity(string id, string type, params (string Key, JsonNode Value)[] properties)
    {
        var node = new JsonObject
        {
            ["id"] = id, ["nodeId"] = id, ["name"] = id, ["type"] = type, ["version"] = 1,
            ["customProperties"] = new JsonObject(), ["metadata"] = new JsonObject()
        };
        foreach (var (key, value) in properties)
            node[key] = value;
        return node;
    }

    public static JsonObject Input(string typeName, string expressionType, string value) => new()
    {
        ["typeName"] = typeName, ["expression"] = new JsonObject { ["type"] = expressionType, ["value"] = value }
    };

    public static JsonObject Connection(string source, string port, string target) => new()
    {
        ["source"] = new JsonObject { ["activity"] = source, ["port"] = port },
        ["target"] = new JsonObject { ["activity"] = target, ["port"] = "In" }
    };
}
