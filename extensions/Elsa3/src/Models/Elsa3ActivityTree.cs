using System.Text.Json;

namespace Elsa3.Models;

/// <summary>
/// Walks every activity of an Elsa 3 activity tree: the listed <see cref="Elsa3Activity.Activities"/> and the activities
/// an activity's properties embed (a ForEach body, Switch cases, If then/else, #6309). An embedded activity is recognised
/// by its shape, as the conversion scan does (#6231): an object with a string <c>type</c>, <c>id</c> and <c>nodeId</c>
/// and a numeric <c>version</c>, outside any typed value.
/// </summary>
public static class Elsa3ActivityTree
{
    /// <summary>
    /// Every activity under <paramref name="root"/>, depth first, with its JSON-pointer path from <c>/root</c>. An
    /// activity's listed children come before the activities its properties embed. An embedded activity that does not
    /// read as an <see cref="Elsa3Activity"/> with <paramref name="options"/> is skipped: conversion reports it.
    /// </summary>
    public static IEnumerable<(Elsa3Activity Activity, string Path, bool IsRoot)> Enumerate(Elsa3Activity? root, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (root is null)
            yield break;

        var stack = new Stack<(Elsa3Activity Activity, string Path, bool IsRoot)>();
        stack.Push((root, "/root", true));
        while (stack.TryPop(out var current))
        {
            yield return current;

            var embedded = new List<(JsonElement Json, string Path)>();
            foreach (var (propertyName, value) in current.Activity.AdditionalProperties ?? new Dictionary<string, JsonElement>())
                FindEmbedded(value, $"{current.Path}/{propertyName}", embedded);
            for (var index = embedded.Count - 1; index >= 0; index--)
                if (Read(embedded[index].Json, options) is { } child)
                    stack.Push((child, embedded[index].Path, false));

            var children = current.Activity.Activities ?? [];
            for (var index = children.Count - 1; index >= 0; index--)
                if (children[index] is { } child)
                    stack.Push((child, $"{current.Path}/activities/{index}", false));
        }
    }

    // An embedded activity's own embedded activities are found when it is visited.
    private static void FindEmbedded(JsonElement value, string path, List<(JsonElement Json, string Path)> found)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object when IsActivity(value):
                found.Add((value, path));
                break;
            // A typed value (a literal, an expression or a memory reference) holds data, never a child activity.
            case JsonValueKind.Object when value.TryGetProperty("expression", out _) || value.TryGetProperty("memoryReference", out _):
                break;
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                    FindEmbedded(property.Value, $"{path}/{property.Name}", found);
                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in value.EnumerateArray())
                    FindEmbedded(item, $"{path}/{index++}", found);
                break;
        }
    }

    // Elsa 3 writes a string type, id and nodeId and a numeric version on every serialized activity.
    private static bool IsActivity(JsonElement value) =>
        value.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String &&
        value.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String &&
        value.TryGetProperty("nodeId", out var nodeId) && nodeId.ValueKind == JsonValueKind.String &&
        value.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number;

    private static Elsa3Activity? Read(JsonElement json, JsonSerializerOptions options)
    {
        try
        {
            var activity = json.Deserialize<Elsa3Activity>(options);
            if (activity is not null)
                activity.AdditionalProperties ??= new Dictionary<string, JsonElement>();
            return activity;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
