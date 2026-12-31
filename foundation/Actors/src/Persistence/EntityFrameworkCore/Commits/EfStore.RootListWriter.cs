using System.Text.Json;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    /// <summary>The stored type and labels, plus their original pairs before provider-specific JSON normalization.</summary>
    internal sealed record RootListHeader(string Type, string Labels, KeyValuePair<string, string>[] Pairs);

    /// <summary>
    /// The list's part of <paramref name="header"/>: its Model and Labels values (the last of a repeated name, as jsonb keeps). A header that is not a JSON
    /// object with both is refused: the list keeps neither as null.
    /// </summary>
    internal static RootListHeader ReadRootListHeader(string header)
    {
        try
        {
            using var document = JsonDocument.Parse(header, new JsonDocumentOptions { MaxDepth = int.MaxValue });
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Model", out var model) &&
                root.TryGetProperty("Labels", out var labels))
            {
                var json = labels.GetRawText();
                return new(model.GetRawText(), json, DurableKeyJson.Read<KeyValuePair<string, string>[]>(json));
            }
        }
        catch (JsonException error) { throw new StoreFormatException("A root header is not valid JSON.", error); }
        throw new StoreFormatException("A root header has no Model or Labels for the actor list.");
    }
}
