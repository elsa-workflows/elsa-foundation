namespace Elsa.Maps.Generator;

/// <summary>
/// Contract checks for the one rule that says where backend projects are, which the maps generator and the versioning
/// calculator share (<see cref="RepoLayout"/>, spec 259).
/// </summary>
public static class ProjectGraphContractTests
{
    private const string Production = "production";
    private const string Test = "test";
    private const string Outside = "outside";

    private static readonly (string Path, string Part)[] Cases =
    [
        ("foundation/A/src/X.csproj", Production),
        ("foundation/A/tests/B/X.csproj", Test),
        ("engine/src/A/X.csproj", Production),
        ("engine/tests/A/X.csproj", Test),
        ("modules/A/src/X.csproj", Production),
        ("modules/A/src/Sub/X.csproj", Production),
        ("modules/A/tests/Sub/X.csproj", Test),
        ("modules/A/src/tests/X.csproj", Test),
        ("hosts/src/A/X.csproj", Production),
        ("hosts/tests/A/X.csproj", Test),
        ("tests/Architecture/Tests/X.csproj", Test),
        ("modules/A/studio/X.csproj", Outside),
        ("modules/A/studio/src/X.csproj", Outside),
        ("modules/A/studio/tests/X.csproj", Outside),
        ("modules/A/templates/src/X.csproj", Outside),
        ("modules/A/X.csproj", Outside),
        ("studio/src/X.csproj", Outside),
        ("tools/x/X.csproj", Outside),
        // The layouts of older commits, which the versioning calculator reads.
        ("essentials/src/A/X.csproj", Production),
        ("extensions/A/src/X.csproj", Production),
        ("extensions/A/studio/src/X.csproj", Outside),
        ("server/apps/A/X.csproj", Production),
        ("server/essentials/src/A/X.csproj", Production),
        ("server/essentials/tests/A/X.csproj", Test),
        ("apps/A/X.csproj", Production),
        ("Essentials/apps/A/X.csproj", Production),
        ("Extensions/A/tests/Sub/X.csproj", Test)
    ];

    public static void Run()
    {
        var wrong = Cases.Where(@case => Part(@case.Path) != @case.Part || RepoLayout.IsProjectPath(@case.Path) != (@case.Part != Outside))
            .Select(@case => $"{@case.Path} should be {@case.Part}")
            .ToArray();
        if (wrong.Length > 0)
            throw new InvalidOperationException($"RepoLayout disagrees with the repository layout: {string.Join("; ", wrong)}.");
        if (RepoLayout.IsProjectPath("modules/Workflows/src/README.md"))
            throw new InvalidOperationException("RepoLayout.IsProjectPath takes a file that is not a project.");

        Console.WriteLine($"Project discovery contract passed: {Cases.Length} path cases.");
    }

    private static string Part(string path) =>
        RepoLayout.IsModulePath(path) ? Production : RepoLayout.IsTestProjectPath(path) ? Test : Outside;
}
