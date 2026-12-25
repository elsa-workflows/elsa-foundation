using System.Text.Json;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    /// <summary>What the list keeps of a header: its type and labels as the readers compare them, and the keys of its definition and correlation id.</summary>
    internal sealed record RootListHeader(string Type, string Labels, byte[]? DefinitionKey, byte[]? CorrelationKey)
    {
        /// <summary>The same for a jsonb column, which can't hold a NUL.</summary>
        internal RootListHeader ForJsonb() => this with { Type = EncodeListFilter(Type), Labels = EncodeListFilter(Labels) };
    }

    /// <summary>
    /// The list's part of <paramref name="header"/>: its Model and Labels values (the last of a repeated name, as jsonb keeps). A header that is not a JSON
    /// object with both is refused, as the list's NOT NULL columns refused the projector's nulls.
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
                var pairs = DurableKeyJson.Read<KeyValuePair<string, string>[]>(labels.GetRawText());
                return new(model.GetRawText(), labels.GetRawText(),
                    ActorListFilter.DefinitionKey(pairs), ActorListFilter.CorrelationKey(pairs));
            }
        }
        catch (JsonException error) { throw new StoreFormatException("A root header is not valid JSON.", error); }
        throw new StoreFormatException("A root header has no Model or Labels for the actor list.");
    }
}
