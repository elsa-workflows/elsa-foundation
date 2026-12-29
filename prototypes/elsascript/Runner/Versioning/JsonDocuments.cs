using System.Text.Json.Nodes;

namespace Innovation;

internal static class JsonDocuments
{
    public static JsonObject[] Envelopes(string text)
    {
        var root = JsonNode.Parse(text, documentOptions: new() { AllowDuplicateProperties = false });
        return root switch
        {
            JsonObject one => [one],
            JsonArray many when many.Count > 0 && many.All(x => x is JsonObject) => [.. many.Cast<JsonObject>()],
            _ => throw new InvalidDataException("Expected a workflow document or a nonempty array of workflow envelopes.")
        };
    }
}
