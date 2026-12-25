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
        ("essentials/src/Workflows/Elsa.Workflows.csproj", Production),
        ("essentials/tests/A/B/X.csproj", Test),
        ("server/apps/Elsa.Workbench.Host/Elsa.Workbench.Host.csproj", Production),
        ("extensions/A/src/X.csproj", Production),
        ("extensions/A/src/Sub/X.csproj", Production),
        ("extensions/A/tests/Sub/X.csproj", Test),
        ("extensions/A/src/tests/X.csproj", Test),
        ("extensions/A/studio/X.csproj", Outside),
        ("extensions/A/studio/src/X.csproj", Outside),
        ("extensions/A/studio/tests/X.csproj", Outside),
        ("extensions/A/templates/src/X.csproj", Outside),
        ("extensions/A/X.csproj", Outside),
        ("studio/src/X.csproj", Outside),
        ("tools/x/X.csproj", Outside),
        // The layouts of older commits, which the versioning calculator reads.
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
        if (RepoLayout.IsProjectPath("essentials/src/Workflows/README.md"))
            throw new InvalidOperationException("RepoLayout.IsProjectPath takes a file that is not a project.");

        Console.WriteLine($"Project discovery contract passed: {Cases.Length} path cases.");
    }

    private static string Part(string path) =>
        RepoLayout.IsModulePath(path) ? Production : RepoLayout.IsTestProjectPath(path) ? Test : Outside;
}
