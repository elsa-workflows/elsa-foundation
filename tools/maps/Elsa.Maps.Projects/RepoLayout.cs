using System.Text.RegularExpressions;

namespace Elsa.Maps.Projects;

/// <summary>Where the backend's code is, and which of it is production code and which is tests.</summary>
/// <remarks>
/// One rule for the working tree and for a commit's git tree alike (spec 259), so the maps and the versioning
/// calculator cannot disagree. Studio code and project templates in a module are not backend code.
/// </remarks>
public static partial class RepoLayout
{
    /// <summary>
    /// A path inside a folder that holds backend projects. The versioning calculator also reads older commits, so the
    /// second line keeps the folders of earlier layouts.
    /// </summary>
    [GeneratedRegex("^(((engine|hosts|(foundation|modules)/[^/]+)/(src|tests)|tests)" +
                    "|(server/)?([Ee]ssentials/(src|tests|apps)|apps)|[Ee]xtensions/[^/]+/(src|tests))/")]
    private static partial Regex BackendFolder { get; }

    /// <summary>True for a project that builds the backend or tests it.</summary>
    public static bool IsProjectPath(string path) => path.EndsWith(".csproj", StringComparison.Ordinal) && BackendFolder.IsMatch(path);

    /// <summary>True for anything in a folder named <c>tests</c>. The build uses the same rule: nothing in there is published.</summary>
    public static bool IsTestPath(string path) =>
        path.StartsWith("tests/", StringComparison.Ordinal) || path.Contains("/tests/", StringComparison.Ordinal);

    /// <summary>True for a backend project in a <c>tests</c> folder.</summary>
    public static bool IsTestProjectPath(string path) => IsProjectPath(path) && IsTestPath(path);

    /// <summary>True for backend production code.</summary>
    public static bool IsModulePath(string path) => BackendFolder.IsMatch(path) && !IsTestPath(path);

    /// <summary>The <c>source</c> / <c>test</c> label the maps group by.</summary>
    public static string Kind(string path) => IsTestPath(path) ? "test" : "source";

    /// <summary>The C# files of the backend's production code.</summary>
    public static IReadOnlyList<string> SourceFiles(RepoContext repo) => repo.ListFiles("*.cs").Where(IsModulePath).ToArray();
}
