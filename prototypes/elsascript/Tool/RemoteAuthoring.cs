using System.Text;
using System.Text.Json;

namespace ElsaScript.Cli;

internal sealed partial class ConnectedClient
{
    private async Task<int> AuthorAsync(CancellationToken token)
    {
        if (command.Name == "pull")
        {
            var result = await SendAsync("source?definition=" + Uri.EscapeDataString(command.Target!), null, token);
            var source = result.GetProperty("source").GetString()!;
            if (command.Get("--output") is { } path)
            {
                if (!path.EndsWith(".elsa", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Choose a new .elsa file.");
                await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await stream.WriteAsync(Encoding.UTF8.GetBytes(source), token);
                output.Print(new { file = path, contract = result.GetProperty("contract") }, $"Saved {command.Target} to {path}");
            }
            else output.Print(result, source);
            return 0;
        }
        if (command.Name == "audit")
        {
            var result = await SendAsync("audit", null, token);
            var lines = result.GetProperty("releases").EnumerateArray().Select(r =>
                $"{r.GetProperty("requestedAt")}  {r.GetProperty("state")}  {r.GetProperty("definition")} v{r.GetProperty("version")}" +
                $"  {r.GetProperty("author")} → {r.GetProperty("publisher")}  {r.GetProperty("proposal")}");
            output.Print(result, string.Join('\n', lines.DefaultIfEmpty("No remote publications.")));
            return 0;
        }
        string? sourceText = null;
        if (command.Target is { } file && command.Name != "proposal")
        {
            if (!file.EndsWith(".elsa", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Choose an .elsa source file.");
            sourceText = await File.ReadAllTextAsync(file, token);
        }
        var id = command.Get("--proposal") ?? command.Get("--preview");
        if (command.Name == "proposal") id = command.Target;
        if (id == null)
        {
            var preview = await SendAsync("proposals", new { source = sourceText, entry = command.Get("--entry") }, token);
            if (command.Name == "preview")
            {
                ShowProposal(preview);
                return 0;
            }
            id = preview.GetProperty("proposal").GetString();
        }
        if (id is not { Length: >= 8 and <= 64 } || !id.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Use at least eight hexadecimal characters of the proposal ID.");
        var route = "proposals/" + id;
        if (command.Name == "proposal")
            ShowProposal(await SendAsync(route, null, token));
        else if (command.Name == "publish")
        {
            var result = await SendAsync(route + "/publish", new { source = sourceText }, token);
            var release = result.GetProperty("release");
            var verb = result.GetProperty("replayed").GetBoolean() ? "Already published" : "Published";
            output.Print(result, $"{verb} {release.GetProperty("definition")} v{release.GetProperty("version")} on {target}\n" +
                $"Artifact {release.GetProperty("artifact")}");
        }
        else
        {
            var result = await SendAsync(route + "/draft", new { inputs = command.Inputs() }, token);
            output.Print(result, $"Draft run {result.GetProperty("run")}\nProposal {result.GetProperty("proposal")}\n" +
                $"elsascript wait {result.GetProperty("run")} --draft --target {target}");
        }
        return 0;
    }

    private void ShowProposal(JsonElement result)
    {
        var p = result.GetProperty("review");
        var diff = p.GetProperty("comparison");
        var changes = diff.GetProperty("changes");
        var lines = new List<string>
        {
            $"{p.GetProperty("definition")}  {p.GetProperty("baseVersion").GetString() ?? "new"} → {p.GetProperty("version")}  · {target}",
            $"Proposal {result.GetProperty("proposal")}",
            $"Author   {p.GetProperty("author")}  · {p.GetProperty("created")}",
            $"Artifact {p.GetProperty("artifact")}",
            $"Inputs {(diff.GetProperty("inputsChanged").GetBoolean() ? "changed" : "unchanged")}" +
                $"  ·  Output {(diff.GetProperty("outputChanged").GetBoolean() ? "changed" : "unchanged")}"
        };
        foreach (var (label, property) in new[] { ("Previous", "previousPins"), ("Proposed", "pins") })
            foreach (var pin in diff.GetProperty(property).EnumerateArray())
                lines.Add($"{label}  {pin.GetProperty("id")} v{pin.GetProperty("version")}  {pin.GetProperty("artifactId")}");
        lines.Add($"Source from line {changes.GetProperty("line")}");
        foreach (var value in changes.GetProperty("removed").EnumerateArray()) lines.Add("- " + value.GetString());
        foreach (var value in changes.GetProperty("added").EnumerateArray()) lines.Add("+ " + value.GetString());
        output.Print(result, string.Join('\n', lines));
    }
}
