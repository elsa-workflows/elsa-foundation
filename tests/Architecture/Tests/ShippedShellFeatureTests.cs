using System.Text.Json;
using CShells.Configuration;
using Xunit;
using static Elsa.Architecture.Tests.RepoPaths;

namespace Elsa.Architecture.Tests;

/// <summary>
/// Every feature that a shell configuration of a server host or image names exists. CShells only warns about a name it
/// doesn't know and starts the shell without that feature, so a missed rename would take the feature out of the host.
/// </summary>
public sealed class ShippedShellFeatureTests
{
    [Fact]
    public void Every_feature_a_shipped_shell_names_exists()
    {
        var known = RuntimeLibraries.FeatureTypes.Select(ShellBuilder.ResolveFeatureName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var named = new[] { "docker", "hosts/src" }
            .SelectMany(root => Directory.EnumerateFiles(Path.Join(RepoRoot, root), "*shells*.json", SearchOption.AllDirectories))
            .Where(path => !IsBuildOutput(path))
            .SelectMany(path => FeatureNames(path).Select(feature => (File: Path.GetRelativePath(RepoRoot, path), Feature: feature)))
            .ToArray();

        Assert.NotEmpty(named);
        Assert.Empty(named.Where(name => !known.Contains(name.Feature)));
    }

    private static IEnumerable<string> FeatureNames(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.GetProperty("CShells").GetProperty("Shells").EnumerateObject()
            .SelectMany(shell => shell.Value.GetProperty("Features").EnumerateObject())
            .Select(feature => feature.Name)
            .ToArray();
    }
}
