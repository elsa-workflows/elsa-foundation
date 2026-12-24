using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Elsa.Versioning.Calculator;

namespace Elsa.Versioning.Publisher;

/// <summary>
/// The packages a release candidate is built from: what the server images ship, read from the definitions those images
/// are built from, plus the few <see cref="AdditionsPath"/> names that no image contains.
/// </summary>
internal static partial class ReleasePackages
{
    public const string AdditionsPath = "tools/versioning/release-packages.txt";
    public const string ProfilesDirectory = "docker/profiles/";
    public const string HostProjectPath = "server/apps/Elsa.Foundation.Host/Elsa.Foundation.Host.csproj";
    public const string HostSettingsPath = "server/apps/Elsa.Foundation.Host/appsettings.json";

    private static readonly JsonDocumentOptions SettingsJson = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>Reads the package ids from the files committed at <paramref name="commit"/>.</summary>
    public static IReadOnlyList<string> Read(GitRepository git, string commit) =>
        ReadBuiltFromSource(git, commit).Union(ReadDefaultFeed(git, commit), StringComparer.OrdinalIgnoreCase).ToArray();

    /// <summary>The packages the profiles install, the ones the Foundation host is compiled with, and the additions.</summary>
    public static IReadOnlyList<string> ReadBuiltFromSource(GitRepository git, string commit)
    {
        var manifests = git.ListTree(commit).Select(entry => entry.Path)
            .Where(path => path.StartsWith(ProfilesDirectory, StringComparison.Ordinal) && path.EndsWith(".txt", StringComparison.Ordinal));
        var hostReferences = XDocument.Parse(ReadText(git, commit, HostProjectPath)).Descendants("ProjectReference")
            .Select(reference => Path.GetFileNameWithoutExtension(((string)reference.Attribute("Include")!).Replace('\\', '/')));

        return manifests.SelectMany(path => PackageIds(ReadText(git, commit, path)).Where(IsOurs))
            .Concat(hostReferences)
            .Concat(PackageIds(ReadText(git, commit, AdditionsPath)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// The packages the Foundation host downloads by default. It pins published versions, so between releases it can
    /// name a package the source no longer has.
    /// </summary>
    private static IEnumerable<string> ReadDefaultFeed(GitRepository git, string commit)
    {
        using var settings = JsonDocument.Parse(ReadText(git, commit, HostSettingsPath), SettingsJson);
        return settings.RootElement.GetProperty("Nuplane").GetProperty("Setup").GetProperty("Feeds").EnumerateArray()
            .SelectMany(feed => feed.GetProperty("IncludePatterns").EnumerateArray())
            .Select(pattern => pattern.GetString()!.Split(' ')[0])
            .Where(IsOurs)
            .ToArray();
    }

    /// <summary>One package per line, optionally followed by a version range; <c>#</c> starts a comment.</summary>
    private static IEnumerable<string> PackageIds(string text) =>
        text.Split('\n').Select(line => line.Split('#')[0].Trim().Split(' ')[0]).Where(id => id.Length > 0);

    /// <summary>Whether this repository builds the package, rather than a third party or elsa-specifications.</summary>
    private static bool IsOurs(string id) => OurPackageId().IsMatch(id);

    private static string ReadText(GitRepository git, string commit, string path) => Encoding.UTF8.GetString(git.ReadBlob($"{commit}:{path}"));

    [GeneratedRegex(@"^Elsa3?\.(?!Specifications\.)\w")]
    private static partial Regex OurPackageId();
}
