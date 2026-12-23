using System.Text.Json;

namespace Innovation;

internal static class ReleaseCommand
{
    private const string Usage = """
        release plan DIR [options]                    Preview versions from HEAD, no tag creation
        release pack DIR --package FILE.elsapack      Write an immutable local package
        release publish DIR --package FILE.elsapack   Verify an existing package, then push ONE annotated tag
        All three accept --remote NAME (default origin), --app-tag TAG, --initialize (new history only).
        Run at the repository root with committed inputs. Use only a trusted remote and checkout.
        Stage the package durably before publishing. Retain the digest printed by the command.
        release inspect FILE.elsapack [--sha256 DIGEST]   Check the package without Git
        run FILE.elsapack --entry ID [--input JSON]   Execute a pinned ElsaScript entry offline
        """;

    public static int Execute(string[] args)
    {
        if (args is [] or ["--help"] or ["help"]) { Console.WriteLine(Usage); return 0; }
        if (args.Length < 2) throw new ArgumentException(Usage);
        var (command, path) = (args[0], args[1]);
        if (command == "inspect")
        {
            if (args.Length != 2 && !(args.Length == 4 && args[2] == "--sha256"))
                throw new ArgumentException(Usage);
            Console.WriteLine(JsonSerializer.Serialize(WorkflowPackage.Load(path, args.ElementAtOrDefault(3)).Manifest, ReleaseJson.Options));
            return 0;
        }
        var options = new Dictionary<string, string>();
        for (int i = 2; i < args.Length; i++)
        {
            var key = args[i];
            if (key == "--initialize" && options.TryAdd(key, "")) continue;
            if (key is not ("--remote" or "--app-tag" or "--package") || ++i >= args.Length ||
                args[i].StartsWith("--", StringComparison.Ordinal) || !options.TryAdd(key, args[i]))
                throw new ArgumentException(Usage);
        }
        var output = options.GetValueOrDefault("--package");
        if (command is not ("plan" or "pack" or "publish") ||
            (command == "plan" ? output != null : output == null || !output.EndsWith(".elsapack", StringComparison.Ordinal)))
            throw new ArgumentException(Usage);

        var git = new GitReleaseHistory(Environment.CurrentDirectory, options.GetValueOrDefault("--remote", "origin"));
        var tag = options.GetValueOrDefault("--app-tag");
        if (tag != null) git.CheckApplicationTag(tag);
        IReleaseHistory history = git;
        var snapshot = history.Read();
        if (snapshot.Head == null && !options.ContainsKey("--initialize"))
            throw new InvalidDataException("No release history. Check the remote. Use --initialize only for a new application.");
        var plan = ReleasePlanner.Plan(snapshot, git.Commit, tag, git.ReadSources(path));
        if (!plan.Replay && snapshot.Head != null)
        {
            if (options.ContainsKey("--initialize"))
                throw new InvalidDataException("History already exists. Remove --initialize and re-plan.");
            git.RequireSuccessor(snapshot.Records[^1].Manifest.SourceCommit);
        }
        if (output != null)
        {
            if (command == "pack" && !File.Exists(output))
            {
                var temp = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { File.WriteAllBytes(temp, plan.Package); File.Move(temp, output, false); }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            if (!File.ReadAllBytes(output).AsSpan().SequenceEqual(plan.Package))
                throw new InvalidDataException("Package differs from the current plan. Rebuild to a new file before publishing.");
        }
        if (command == "publish" && !plan.Replay) history.Publish(plan.Record);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            tag = GitReleaseHistory.TagName(plan.Record.Sequence), plan.Replay, published = plan.Replay || command == "publish",
            plan.Record.ArtifactSha256, plan.Record.Manifest
        }, ReleaseJson.Options));
        return 0;
    }
}
