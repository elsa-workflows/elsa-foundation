namespace Elsa.Architecture.Tests;

internal static class JsonSourceFixtureDirectory
{
    // macOS normally puts TMPDIR under the /var symlink. Source validation rejects linked ancestors.
    // The repository-level bin directory keeps fixture projects out of module and source inventories.
    private static readonly string? OutputRoot = OperatingSystem.IsMacOS() ? Path.Join(RepoPaths.RepoRoot, "bin") : null;

    internal static string ParentPrefix =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(OutputRoot ?? Path.GetTempPath())) + Path.DirectorySeparatorChar;

    internal static string Create(string prefix)
    {
        if (OutputRoot is null) return Directory.CreateTempSubdirectory(prefix).FullName;
        if (new DirectoryInfo(OutputRoot).LinkTarget is not null)
            throw new IOException($"JSON source fixture output cannot be a symbolic link: {OutputRoot}");

        return Directory.CreateDirectory(Path.Join(OutputRoot, prefix + Guid.NewGuid().ToString("N"))).FullName;
    }
}
