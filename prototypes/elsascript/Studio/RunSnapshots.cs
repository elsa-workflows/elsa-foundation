using System.Text.Json;
using ElsaScript;
using ElsaScript.Hosting;

namespace Innovation.Studio;

// Only the dedicated, explicitly mounted local export directory is visible to this host mode.
internal static class RunSnapshots
{
    private sealed record Entry(long Revision, ScriptEvent Step);
    private sealed record Snapshot(string Run, string Definition, string Artifact, string Version, string Source,
        DateTimeOffset ObservedAt, string Status, string[] Imports, Entry[] History, bool Waiting,
        JsonElement? Task, JsonElement? Output, JsonElement[]? Tasks, JsonElement? Fault, string? Parent, string? Origin);

    public static object Read(string path)
    {
        var language = new LanguageService(new Catalog());
        var reports = new List<Snapshot>();
        foreach (var file in new DirectoryInfo(path).EnumerateFiles("*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(file.Name);
            if (id.Length != 64 || !id.All(char.IsAsciiHexDigit) || file.LinkTarget != null) continue;
            try
            {
                if (file.Length > 4_000_000) throw new InvalidDataException("This snapshot exceeds 4 MB.");
                var item = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(file.FullName), JsonSerializerOptions.Web);
                if (item == null || item.Run != id || item.Source == null || item.Imports == null || item.History == null ||
                    item.Artifact == null || item.History.Any(e => e?.Step == null || e.Step.At.Line < 1))
                    throw new JsonException();
                reports.Add(item);
            }
            catch (JsonException)
            {
                throw new InvalidDataException($"Could not read the snapshot for run {id[..10]}. Restore the file or export the run again.");
            }
        }
        return reports.OrderByDescending(r => r.ObservedAt).Select(r => new { report = r, colors = language.Highlight(r.Source) }).ToArray();
    }
}
