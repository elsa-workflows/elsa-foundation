using System.Text.RegularExpressions;

namespace Elsa.Docs.Reference;

/// <summary>A failure the generator reports as one message and exit code 1.</summary>
internal sealed class GeneratorException(string message) : Exception(message);

/// <summary>The repository the generator runs in.</summary>
internal sealed record Repository(string Root)
{
    /// <summary>Where the generated pages live, relative to <see cref="Root"/>.</summary>
    public const string ReferenceFolder = "website/docs/reference";

    public string ReferencePath => Path.Combine(Root, ReferenceFolder);

    public static Repository Discover()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Elsa.Server.slnx")))
                    return new Repository(directory.FullName);
            }
        }

        throw new GeneratorException("Could not find the repository root (the folder that holds Elsa.Server.slnx). Run the generator inside the repository.");
    }
}

/// <summary>
/// Fails when a project that declares an activity class is not referenced by this tool, so a new activity project
/// cannot drop out of the reference without a word.
/// </summary>
internal static partial class Coverage
{
    [GeneratedRegex(@"^\s*\[Activity(\(|\])", RegexOptions.Multiline)]
    private static partial Regex ActivityDeclaration();

    [GeneratedRegex(@"<AssemblyName>\s*([^<\s]+)\s*</AssemblyName>")]
    private static partial Regex AssemblyNameProperty();

    public static void RequireEveryActivityProject(Repository repo)
    {
        var roots = new List<string> { Path.Combine(repo.Root, "essentials", "src") };
        roots.AddRange(Directory.EnumerateDirectories(Path.Combine(repo.Root, "extensions"))
            .Select(extension => Path.Combine(extension, "src"))
            .Where(Directory.Exists));

        var missing = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in roots.SelectMany(root => Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)))
        {
            if (IsBuildOutput(file) || !ActivityDeclaration().IsMatch(File.ReadAllText(file)))
                continue;

            var project = NearestProject(file) ?? throw new GeneratorException($"No project holds {Relative(repo, file)}.");
            var assembly = AssemblyName(project);
            if (!File.Exists(Path.Combine(AppContext.BaseDirectory, assembly + ".dll")))
                missing.Add(Relative(repo, project));
        }

        if (missing.Count > 0)
            throw new GeneratorException(
                "These projects declare activities, but the reference generator does not reference them, so their activities " +
                "would be left out of the reference. Add a ProjectReference to each in " +
                "tools/docs/reference/Elsa.Docs.Reference/Elsa.Docs.Reference.csproj:" + Environment.NewLine +
                string.Join(Environment.NewLine, missing.Select(project => " - " + project)));
    }

    private static bool IsBuildOutput(string file)
    {
        var segments = file.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return segments.Contains("bin") || segments.Contains("obj");
    }

    private static string? NearestProject(string file)
    {
        for (var directory = new FileInfo(file).Directory; directory is not null; directory = directory.Parent)
        {
            var project = directory.EnumerateFiles("*.csproj").FirstOrDefault();
            if (project is not null)
                return project.FullName;
        }

        return null;
    }

    private static string AssemblyName(string project)
    {
        var match = AssemblyNameProperty().Match(File.ReadAllText(project));
        return match.Success ? match.Groups[1].Value : Path.GetFileNameWithoutExtension(project);
    }

    private static string Relative(Repository repo, string path) => Path.GetRelativePath(repo.Root, path).Replace('\\', '/');
}

/// <summary>A generated block inside a hand-written file, between two marker comments.</summary>
internal sealed record ManagedBlock(string RelativePath, string Name, string Content)
{
    private string Start => $"<!-- generated:{Name}:start -->";
    private string End => $"<!-- generated:{Name}:end -->";

    /// <summary>The file with the block replaced, or null when the file has no markers.</summary>
    public string? Apply(string file)
    {
        var start = file.IndexOf(Start, StringComparison.Ordinal);
        var end = file.IndexOf(End, StringComparison.Ordinal);
        if (start < 0 || end < start)
            return null;
        return file[..(start + Start.Length)] + "\n" + Content + End + file[(end + End.Length)..];
    }
}

/// <summary>Writes the generated pages, or checks that the committed ones are current.</summary>
internal static class Pages
{
    public static int WriteBlocks(Repository repo, IEnumerable<ManagedBlock> blocks)
    {
        foreach (var block in blocks)
        {
            var path = Path.Combine(repo.Root, block.RelativePath);
            var current = Normalize(File.ReadAllText(path));
            var updated = block.Apply(current) ?? throw new GeneratorException($"{block.RelativePath} has no generated:{block.Name} markers.");
            if (updated != current)
                File.WriteAllText(path, updated);
        }

        return 0;
    }

    public static IEnumerable<string> CheckBlocks(Repository repo, IEnumerable<ManagedBlock> blocks)
    {
        foreach (var block in blocks)
        {
            var path = Path.Combine(repo.Root, block.RelativePath);
            var current = File.Exists(path) ? Normalize(File.ReadAllText(path)) : "";
            var updated = block.Apply(current);
            if (updated is null)
                yield return $"no generated:{block.Name} markers: {block.RelativePath}";
            else if (updated != current)
                yield return $"out of date: {block.RelativePath} (generated:{block.Name})";
        }
    }

    public static int Write(Repository repo, IReadOnlyDictionary<string, string> pages)
    {
        var root = repo.ReferencePath;
        var stale = Existing(root).Where(path => !pages.ContainsKey(path)).ToArray();
        foreach (var path in stale)
            File.Delete(Path.Combine(root, path));
        foreach (var directory in Directory.Exists(root)
                     ? Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).ToArray()
                     : [])
        {
            if (!Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
        }

        var written = 0;
        foreach (var (path, content) in pages)
        {
            var full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            if (File.Exists(full) && File.ReadAllText(full) == content)
                continue;
            File.WriteAllText(full, content);
            written++;
        }

        Console.WriteLine($"Reference: {pages.Count} pages under {Repository.ReferenceFolder}; {written} written, {stale.Length} removed.");
        return 0;
    }

    public static int Check(Repository repo, IReadOnlyDictionary<string, string> pages, IEnumerable<ManagedBlock> blocks)
    {
        var root = repo.ReferencePath;
        var problems = CheckBlocks(repo, blocks).ToList();
        foreach (var (path, content) in pages)
        {
            var full = Path.Combine(root, path);
            if (!File.Exists(full))
                problems.Add($"missing: {path}");
            else if (Normalize(File.ReadAllText(full)) != content)
                problems.Add($"out of date: {path}");
        }

        problems.AddRange(Existing(root).Where(path => !pages.ContainsKey(path)).Select(path => $"no longer generated: {path}"));

        if (problems.Count == 0)
        {
            Console.WriteLine($"Reference is current: {pages.Count} pages under {Repository.ReferenceFolder}.");
            return 0;
        }

        Console.Error.WriteLine($"The reference under {Repository.ReferenceFolder} is out of date:");
        foreach (var problem in problems.Order(StringComparer.Ordinal))
            Console.Error.WriteLine(" - " + problem);
        Console.Error.WriteLine("Run: dotnet run --project tools/docs/reference/Elsa.Docs.Reference");
        return 1;
    }

    // Git may check the pages out with CRLF on Windows; the generator writes LF.
    internal static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static IEnumerable<string> Existing(string root) => Directory.Exists(root)
        ? Directory.EnumerateFiles(root, "*.md", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
        : [];
}
