using System.IO.Compression;
using System.Text.Json;
using Elsa.Serialization.Core;
using Elsa3.Migration.Tooling.Report;
using Elsa3.Migration.Tooling.SuspectedSecrets;
using Elsa3.Models;

namespace Elsa3.Migration.Tooling;

/// <summary>One Elsa 3 definition read from the export, with the file it came from relative to the export root.</summary>
internal sealed record ExportItem(string File, Elsa3WorkflowDefinition Definition);

/// <summary>What <see cref="ExportInputReader"/> read: the definitions, the findings of files it could not use and where the definitions appear to hold secrets.</summary>
internal sealed record ExportInput(
    IReadOnlyList<ExportItem> Items,
    IReadOnlyList<CollectedInputFinding> InputFindings,
    IReadOnlyList<ReportSuspectedSecret> SuspectedSecrets);

/// <summary>What one file holds.</summary>
/// <param name="FindingCode">The code of the finding on the file, or null.</param>
/// <param name="UnreadableParts">The JSON path of the part that keeps a definition from being read (member names and indexes only, never a value).</param>
/// <param name="SuspectedSecrets">Where its definitions appear to hold secrets, those with an unreadable part included.</param>
internal sealed record ParsedFile(
    IReadOnlyList<Elsa3WorkflowDefinition> Definitions,
    string? FindingCode,
    IReadOnlyList<string> UnreadableParts,
    IReadOnlyList<ReportSuspectedSecret> SuspectedSecrets);

/// <summary>
/// Reads an Elsa 3 export (spec 1237 FR-011, edge cases): a folder searched recursively for <c>*.json</c>, or a zip.
/// Files are read in ordinal order of their relative path ('/' separators; a zip entry path as it is). Each file holds one
/// definition or an array of them. A file that is not valid JSON, or valid JSON that holds no Elsa 3 definition, becomes
/// an input finding and the run continues. It needs no shell, so its refusals come before composition.
/// </summary>
internal static class ExportInputReader
{
    /// <param name="exportPath">A folder or a .zip file.</param>
    /// <param name="excludedFolder">
    /// A folder inside an export folder that is not read: the run's own output folder, so a run whose <c>--out</c> lies
    /// inside the export does not read its previous report and migrated content as input.
    /// </param>
    public static (ExportInput? Input, MigrationRefusal? Refusal) Read(string exportPath, string? excludedFolder = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportPath);

        IReadOnlyList<(string File, byte[] Content)> files;
        if (Directory.Exists(exportPath))
        {
            try
            {
                files = ReadFolder(exportPath, excludedFolder);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return (null, new(MigrationRefusal.InputUnreadable, "A file or folder in the export folder cannot be read; check that the user who runs the migration may read everything in that folder."));
            }
        }
        else if (File.Exists(exportPath) && string.Equals(Path.GetExtension(exportPath), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                files = ReadZip(exportPath);
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return (null, new(MigrationRefusal.InputUnreadable, "The export .zip cannot be opened; check that it is a complete zip file and that the user who runs the migration may read it."));
            }
        }
        else
        {
            return (null, new(MigrationRefusal.InputMissing, "The export path does not exist, or is neither a folder nor a .zip file; pass the folder that holds the exported Elsa 3 .json files, or one .zip of them."));
        }

        var items = new List<ExportItem>();
        var findings = new List<CollectedInputFinding>();
        var suspectedSecrets = new List<ReportSuspectedSecret>();
        foreach (var (file, content) in files)
        {
            var parsed = Parse(content);
            if (parsed.FindingCode is not null)
                findings.Add(new(file, InputFinding(parsed.FindingCode)));
            findings.AddRange(parsed.UnreadableParts.Select(path => new CollectedInputFinding(file, InputFinding(Elsa3MigrationToolingCodes.DefinitionUnreadable, path))));
            items.AddRange(parsed.Definitions.Select(definition => new ExportItem(file, definition)));
            suspectedSecrets.AddRange(parsed.SuspectedSecrets);
        }

        return items.Count == 0
            ? (null, new(MigrationRefusal.InputEmpty, "No file in the export holds an Elsa 3 workflow definition; the export has to hold .json files as Elsa 3 exports them, each with one workflow definition or an array of them."))
            : (new ExportInput(items, findings, suspectedSecrets), null);
    }

    /// <summary>
    /// Parses one file into the definitions it holds. A file that is not valid JSON yields none and
    /// <see cref="Elsa3MigrationToolingCodes.InputUnreadable"/>; an element that is no Elsa 3 definition is left out, and
    /// the file then carries one <see cref="Elsa3MigrationDiagnosticCodes.UnsupportedInputKind"/> finding, while its other
    /// definitions are still read. An element that is a definition (version id, definition id, root) but has a part the
    /// model does not read is left out too, and <see cref="ParsedFile.UnreadableParts"/> names that part. A UTF-8 byte order mark is accepted, as the startup import accepts it.
    /// </summary>
    internal static ParsedFile Parse(byte[] content)
    {
        var json = content.AsMemory();
        if (json.Span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            json = json[3..];

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return new([], Elsa3MigrationToolingCodes.InputUnreadable, [], []);
        }

        using (document)
        {
            var elements = document.RootElement.ValueKind switch
            {
                JsonValueKind.Array => document.RootElement.EnumerateArray().ToArray(),
                JsonValueKind.Object => [document.RootElement],
                _ => []
            };

            var findingCode = elements.Length == 0 ? Elsa3MigrationDiagnosticCodes.UnsupportedInputKind : null;
            var definitions = new List<Elsa3WorkflowDefinition>();
            var unreadable = new List<string>();
            var suspectedSecrets = new List<ReportSuspectedSecret>();
            for (var index = 0; index < elements.Length; index++)
            {
                if (!IsDefinition(elements[index]))
                {
                    findingCode = Elsa3MigrationDiagnosticCodes.UnsupportedInputKind;
                    continue;
                }

                suspectedSecrets.AddRange(SuspectedSecretScanner.Scan(elements[index]));
                try
                {
                    definitions.Add(elements[index].Deserialize<Elsa3WorkflowDefinition>(JsonBaseline.Options)!);
                }
                catch (JsonException exception)
                {
                    // The path the serializer stopped at, relative to this definition; in an array, under its index.
                    var path = exception.Path is { Length: > 0 } part && part.StartsWith('$') ? part[1..] : string.Empty;
                    unreadable.Add(document.RootElement.ValueKind == JsonValueKind.Array ? $"$[{index}]{path}" : $"${path}");
                }
            }

            return new(definitions, findingCode, unreadable, suspectedSecrets);
        }
    }

    /// <summary>An Elsa 3 definition export carries a version id, a definition id and a root activity.</summary>
    private static bool IsDefinition(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(id.GetString())
        && element.TryGetProperty("definitionId", out var definitionId) && definitionId.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(definitionId.GetString())
        && element.TryGetProperty("root", out var root) && root.ValueKind == JsonValueKind.Object;

    private static CollectedFinding InputFinding(string code, string? path = null) =>
        // The text comes from the code table's fixed text; nothing of the file's content is kept.
        new(code, FindingSeverity.Error, FindingStage.Input, path, null, code, null);

    // *.json in any letter case on every platform, as the zip path matches it, so folder input reads the same files
    // on Windows and Linux (FR-022). Unreadable entries throw, and the caller refuses the run.
    private static readonly EnumerationOptions JsonFiles = new()
    {
        RecurseSubdirectories = true,
        MatchCasing = MatchCasing.CaseInsensitive,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
    };

    private static IReadOnlyList<(string File, byte[] Content)> ReadFolder(string root, string? excludedFolder)
    {
        // A folder strictly inside the export is left out. An output folder that is the export root leaves out only the
        // files a run writes there; one above the root excludes nothing.
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var rootPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        var excluded = excludedFolder is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(excludedFolder)) + Path.DirectorySeparatorChar;
        var outputIsRoot = excluded is not null && string.Equals(excluded, rootPrefix, comparison);
        if (excluded is not null && (excluded.Length <= rootPrefix.Length || !excluded.StartsWith(rootPrefix, comparison)))
            excluded = null;
        return Directory.EnumerateFiles(root, "*.json", JsonFiles)
            .Where(path => excluded is null || !Path.GetFullPath(path).StartsWith(excluded, comparison))
            .Select(path => (File: Path.GetRelativePath(root, path).Replace('\\', '/'), Path: path))
            .Where(file => !IsPlatformSidecar(file.File) && !(outputIsRoot && IsRunOutput(file.File, comparison)))
            .OrderBy(file => file.File, StringComparer.Ordinal)
            .Select(file => (file.File, File.ReadAllBytes(file.Path)))
            .ToArray();
    }

    /// <summary>macOS archive metadata: <c>__MACOSX/</c> entries and <c>._name</c> resource-fork sidecars, never definitions.</summary>
    private static bool IsPlatformSidecar(string relativePath)
    {
        // Older Windows tools write zip entry names with backslashes.
        var path = relativePath.Replace('\\', '/');
        return path.StartsWith("__MACOSX/", StringComparison.Ordinal)
               || path.Split('/')[^1].StartsWith("._", StringComparison.Ordinal);
    }

    /// <summary>What a run writes into its output folder: report.json, migrated/ and its staging folder.</summary>
    private static bool IsRunOutput(string relativePath, StringComparison comparison) =>
        string.Equals(relativePath, "report.json", comparison)
        || relativePath.StartsWith("migrated/", comparison)
        || relativePath.StartsWith(".staging-", comparison);

    private static IReadOnlyList<(string File, byte[] Content)> ReadZip(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        return archive.Entries
            .Where(entry => !entry.FullName.EndsWith('/') && entry.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !IsPlatformSidecar(entry.FullName))
            .OrderBy(entry => entry.FullName, StringComparer.Ordinal)
            .Select(entry =>
            {
                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                return (entry.FullName, buffer.ToArray());
            })
            .ToArray();
    }
}
