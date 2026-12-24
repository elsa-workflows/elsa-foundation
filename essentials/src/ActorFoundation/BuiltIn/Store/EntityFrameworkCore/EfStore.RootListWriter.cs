using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

// The writer's actor list and workflow history rows on PostgreSQL and shipped SQLite (#6350, owner decision of 2 December).
// On a profile with the sequenced journal, every statement that changes a root's checkpoint row (reference, revision, header, status, terminal
// marks, Park metadata, retirement) is followed in its transaction by one statement that projects that row: the list row
// from the Instances row, with its Type and Labels (PostgreSQL: from the host when the header changed), and the history row when the
// revision advanced. No trigger on Instances projects either table. PostgreSQL parses no header; SQLite reads Type and Labels
// with its cheap -> inside the statement, as its readers compare them.
public sealed partial class EfStore
{
    /// <summary>Whether the writer, and no trigger, keeps the actor list and workflow history: a PostgreSQL profile, or a shipped
    /// SQLite install, with the sequenced journal.</summary>
    internal static bool WritesRootList(KernelDb db) => db.UsesRootSequencedJournal && (db.Database.IsNpgsql() || db.UsesSqliteShippedInstall);

    /// <summary>What the list keeps of a header: its type and labels as the readers compare them, and the keys of its definition and correlation id.</summary>
    internal sealed record RootListHeader(string Type, string Labels, byte[]? DefinitionKey, byte[]? CorrelationKey);

    /// <summary>
    /// The list's part of <paramref name="header"/>: its Model and Labels values (the last of a repeated name, as jsonb keeps),
    /// with NUL and backslash escaped as <see cref="EncodeListFilter"/> does, for a jsonb cast. A header that is not a JSON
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
                return new(EncodeListFilter(model.GetRawText()), EncodeListFilter(labels.GetRawText()),
                    ActorListFilter.DefinitionKey(pairs), ActorListFilter.CorrelationKey(pairs));
            }
        }
        catch (JsonException error) { throw new StoreFormatException("A root header is not valid JSON.", error); }
        throw new StoreFormatException("A root header has no Model or Labels for the actor list.");
    }

    /// <summary>
    /// Projects one root's checkpoint row through EF's connection after a statement changed it. <paramref name="header"/> is
    /// the header the statement wrote, or null when it left the header as it was.
    /// </summary>
    internal static async Task WriteRootListAsync(KernelDb db, string actor, string? header, CancellationToken token)
    {
        if (!WritesRootList(db)) return;
        await RootListStatements.For(db).WriteAsync(db, actor, header, token);
    }
}

internal static class RootListSqlExtensions
{
    /// <summary>Applies <paramref name="map"/> to the text, for install templates that are rendered in one expression.</summary>
    internal static string Pipe(this string text, Func<string, string> map) => map(text);
}
