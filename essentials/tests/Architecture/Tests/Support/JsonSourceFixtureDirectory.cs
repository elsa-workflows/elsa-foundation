namespace Elsa.Architecture.Tests;

internal static class JsonSourceFixtureDirectory
{
    // macOS normally puts TMPDIR under the /var symlink. Source validation rejects linked ancestors.
    private static readonly string? OutputRoot = OperatingSystem.IsMacOS() ? AppContext.BaseDirectory : null;

    internal static string ParentPrefix =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(OutputRoot ?? Path.GetTempPath())) + Path.DirectorySeparatorChar;

    internal static string Create(string prefix) => OutputRoot is null
        ? Directory.CreateTempSubdirectory(prefix).FullName
        : Directory.CreateDirectory(Path.Join(OutputRoot, prefix + Guid.NewGuid().ToString("N"))).FullName;
}
