using System.Text.Json.Nodes;

namespace Innovation.Studio;

internal static class JsonDiagram
{
    internal static object Project(string source)
    {
        var roots = JsonDocuments.Envelopes(source)
            .Select(doc => Activity(((doc["state"] ?? doc)["rootActivity"] ?? doc).AsObject())).ToArray();
        return new { diagram = roots.Length == 1 ? roots[0] : new Step("Definitions", "collection", roots) };
    }

    internal static Step Activity(JsonObject node)
    {
        var activity = node["activityVersionId"]?.GetValue<string>() ?? throw new InvalidDataException("Expected an Elsa root activity with activityVersionId.");
        var structure = node["structure"];
        if (structure?["kind"]?.GetValue<string>() == "elsa.sequence.structure" &&
            structure["payload"]?["activities"] is JsonArray children)
            return new("Sequence", "block", children.Select(child => Activity(child?.AsObject() ??
                throw new InvalidDataException("A sequence child is missing."))).ToArray());
        var id = node["nodeId"]?.GetValue<string>();
        return new((id == null ? activity : $"{id} · {activity}") + (structure == null ? "" : " (opaque structure)"), "call", []);
    }
}
