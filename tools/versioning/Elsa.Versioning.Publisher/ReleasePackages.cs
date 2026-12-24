using System.Text;
using Elsa.Versioning.Calculator;

namespace Elsa.Versioning.Publisher;

/// <summary>The reviewed list of packages a release candidate is built from, one package id per line; <c>#</c> starts a comment.</summary>
internal static class ReleasePackages
{
    public const string RelativePath = "tools/versioning/release-packages.txt";

    /// <summary>Reads the list as committed at <paramref name="commit"/>.</summary>
    public static IReadOnlyList<string> Read(GitRepository git, string commit) => Parse(Encoding.UTF8.GetString(git.ReadBlob($"{commit}:{RelativePath}")));

    public static IReadOnlyList<string> Parse(string text) =>
        text.Split('\n').Select(line => line.Split('#')[0].Trim()).Where(id => id.Length > 0).ToArray();
}
