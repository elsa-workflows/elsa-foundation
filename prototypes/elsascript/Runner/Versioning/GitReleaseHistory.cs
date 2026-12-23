using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Globalization;

namespace Innovation;

/// <summary>One protected numbered tag series in a trusted, single-application Git checkout.</summary>
public sealed class GitReleaseHistory : IReleaseHistory
{
    private const string Prefix = "refs/tags/elsa/releases/";
    private readonly string remote;
    private readonly string root;
    public string Commit { get; }

    public GitReleaseHistory(string root, string remote)
    {
        if (remote.Length == 0 || !char.IsAsciiLetterOrDigit(remote[0]) ||
            remote.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))
            throw new ArgumentException("Supply a configured remote name.");
        this.root = root;
        this.remote = remote;
        var urls = Git("remote", "get-url", "--all", remote).TrimEnd();
        if (urls.Length == 0 || urls.Contains('\n') || urls != Git("remote", "get-url", "--push", "--all", remote).TrimEnd())
            throw new InvalidDataException("Release history needs a single shared fetch and push URL.");
        Commit = Git("rev-parse", "--verify", "HEAD^{commit}").Trim();
    }

    public static string TagName(int sequence) => "elsa/releases/" + sequence.ToString("D6", CultureInfo.InvariantCulture);

    public void CheckApplicationTag(string tag)
    {
        var name = "refs/tags/" + tag;
        if (tag.StartsWith("elsa/releases/", StringComparison.Ordinal) || !Run(null, true, "check-ref-format", name).Success)
            throw new InvalidDataException("Invalid or reserved application tag.");
        var line = Git("ls-remote", "--refs", remote, name).TrimEnd();
        if (!line.EndsWith("\t" + name, StringComparison.Ordinal) || line.Contains('\n'))
            throw new InvalidDataException($"Missing application tag {tag} on {remote}.");
        Fetch(name);
        if (Git("rev-parse", "--verify", line.Split('\t')[0] + "^{commit}").Trim() != Commit)
            throw new InvalidDataException($"Application tag {tag} does not point to the checked-out commit.");
    }

    public void RequireSuccessor(string prior)
    {
        if (!Run(null, true, "merge-base", "--is-ancestor", prior, Commit).Success)
            throw new InvalidDataException("Stale or unrelated release. Fetch full history and release a descendant of the last recorded commit.");
    }

    public Dictionary<string, string> ReadSources(string folder)
    {
        folder = folder.TrimEnd('/');
        if (string.IsNullOrEmpty(folder) || folder.Split('/').Any(s => s is "" or "." or "..") ||
            folder.Contains(':') || folder.Contains('\\') || folder.Any(char.IsControl))
            throw new ArgumentException("Use a repository-relative workflow directory, e.g. Workflows.");
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var listing = Git("ls-tree", "-z", Commit + ":" + folder);
        foreach (var row in listing.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var pieces = row.Split('\t', 2);
            var file = pieces[1];
            if (!file.EndsWith(".elsa", StringComparison.Ordinal) && !file.EndsWith(".json", StringComparison.Ordinal))
                continue;
            var fields = pieces[0].Split(' ');
            if (fields[0] is not ("100644" or "100755"))
                throw new InvalidDataException($"Expected a regular file: {file}");
            files.Add(file, Git("cat-file", "blob", fields[2]).TrimStart('\uFEFF'));
        }
        return files;
    }

    public ReleaseSnapshot Read()
    {
        var lines = Git("ls-remote", "--refs", remote, Prefix + "*").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var tags = lines.Select(line => line.TrimEnd('\r').Split('\t')).ToDictionary(x => x[1], x => x[0]);
        // Fetch the objects explicitly, including on runners checked out without tags. Do not update local tags.
        foreach (var batch in tags.Keys.Chunk(128)) Fetch(batch);
        var records = new List<ReleaseRecord>();
        string? head = null;
        for (int i = 1; i <= tags.Count; ++i)
        {
            var name = TagName(i);
            if (!tags.TryGetValue("refs/tags/" + name, out var oid))
                throw new InvalidDataException($"Release history gap or noncanonical tag at {name}.");
            var raw = Git("cat-file", "tag", oid);
            var split = raw.IndexOf("\n\n", StringComparison.Ordinal);
            if (split < 0) throw new InvalidDataException($"Missing annotation: {name}");
            var record = JsonSerializer.Deserialize<ReleaseRecord>(raw[(split + 2)..], ReleaseJson.Options)
                ?? throw new InvalidDataException($"Empty release record: {name}");
            ReleasePlanner.Validate(record.Manifest);
            if (record.Sequence != i || record.Previous != head || record.ArtifactSha256.Length != 64 ||
                !record.ArtifactSha256.All(char.IsAsciiHexDigit) ||
                !raw.StartsWith($"object {record.Manifest.SourceCommit}\ntype commit\ntag {name}\n", StringComparison.Ordinal))
                throw new InvalidDataException($"Inconsistent release history at {name}.");
            records.Add(record);
            head = oid;
        }
        return new(head, records);
    }

    private void Fetch(params string[] names) =>
        Git(["fetch", "--no-tags", "--no-write-fetch-head", "--no-recurse-submodules", remote, .. names]);

    public void Publish(ReleaseRecord record)
    {
        var name = TagName(record.Sequence);
        var annotation = JsonSerializer.Serialize(record, ReleaseJson.Options);
        var tag = $"object {Commit}\ntype commit\ntag {name}\ntagger ElsaScript <release@elsascript.invalid> " +
            $"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()} +0000\n\n{annotation}\n";
        // Construct an unattached annotated tag object. Never edit an application tag or push a branch.
        var oid = Run(tag, false, "mktag").Output.Trim();
        var result = Run(null, true, "push", "--no-follow-tags", "--recurse-submodules=no", remote,
            $"{oid}:refs/tags/{name}");
        if (result.Success) return;

        // A competing builder may have won, or Git may have lost the success response.
        var winner = Read().Records.ElementAtOrDefault(record.Sequence - 1);
        if (winner == null) throw new IOException($"Git could not publish {name}. Check tag permissions and retry.");
        if (JsonSerializer.Serialize(winner, ReleaseJson.Options) != annotation)
            throw new InvalidDataException($"{name} was claimed by another build. Re-plan and rebuild before deploying.");
    }

    private string Git(params string[] args) => Run(null, false, args).Output;

    private (bool Success, string Output) Run(string? input, bool allowFailure, params string[] args)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true, StandardOutputEncoding = new UTF8Encoding(false, true),
            StandardInputEncoding = new UTF8Encoding(false)
        };
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        foreach (var part in args) start.ArgumentList.Add(part);
        using var process = Process.Start(start) ?? throw new IOException("Unable to start Git.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (input != null) process.StandardInput.Write(input);
        process.StandardInput.Close();
        if (!process.WaitForExit(60000))
        {
            process.Kill(true);
            throw new IOException($"git {args[0]} timed out.");
        }
        _ = error.GetAwaiter().GetResult(); // Do not echo remote URLs or authentication details.
        if (process.ExitCode != 0 && !allowFailure)
            throw new IOException($"git {args[0]} failed ({process.ExitCode}). Check the repository, remote, history and committed workflow path.");
        return (process.ExitCode == 0, output.GetAwaiter().GetResult());
    }
}
