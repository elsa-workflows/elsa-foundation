using System.Text.RegularExpressions;
using Xunit;

namespace Elsa.Architecture.Tests;

/// <summary>
/// Real packs of a one-class library against its last stable release: a package whose version step is smaller than the
/// change to its public API fails the pack (ADR 0067). The same <c>major.minor</c> allows no change, a higher minor allows
/// additions, and a higher major allows everything.
/// </summary>
public sealed class PackagePublicApiStepTests(PackagePublicApiStepTests.ReleasedLibrary released) : IClassFixture<PackagePublicApiStepTests.ReleasedLibrary>
{
    private const string Unchanged = "public static string Greet(string name) => name + '!';";

    [Theory]
    [InlineData("4.0.2", Unchanged)]
    [InlineData("4.1.0-preview", Unchanged + "public static void Added() { }")]
    [InlineData("5.0.0", "")]
    public void A_step_as_large_as_the_change_is_packed(string version, string members)
    {
        var (exitCode, output) = released.PackNext(version, members);

        Assert.True(exitCode == 0, output);
    }

    [Theory]
    [InlineData("4.0.2-preview", Unchanged + "public static void Added() { }", "CP0002")]
    [InlineData("4.1.0", "", "CP0002")]
    [InlineData("4.1.0", "public static string Greet(object name) => name + \"!\";", "CP0002")]
    [InlineData("4.1.0", "public static string Greet(string renamed) => renamed + '!';", "CP0017")]
    public void A_step_smaller_than_the_change_fails_the_pack(string version, string members, string code)
    {
        var (exitCode, output) = released.PackNext(version, members);

        Assert.NotEqual(0, exitCode);
        Assert.Contains($"error {code}", output, StringComparison.Ordinal);
    }

    /// <summary>A release the feed no longer holds cannot be compared with, which must not pass for an unchanged API.</summary>
    [Fact]
    public void A_release_that_is_missing_from_the_feed_fails_the_pack()
    {
        var (exitCode, output) = released.PackNext("4.0.9", Unchanged, releasedVersion: "4.0.8");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("NU1102", output, StringComparison.Ordinal);
    }

    /// <summary><c>Fixture.Lib</c> 4.0.1 on a feed of its own.</summary>
    public sealed class ReleasedLibrary : IDisposable
    {
        private const string ReleasedVersion = "4.0.1";

        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory(nameof(PackagePublicApiStepTests));

        private string NuGetConfig => Path.Join(root.FullName, "NuGet.config");

        public ReleasedLibrary()
        {
            var feed = root.CreateSubdirectory("feed").FullName;
            var packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
                ?? Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
            // A package folder of its own keeps the fixture's package out of the machine's.
            File.WriteAllText(NuGetConfig, $"""
                <configuration>
                  <config><add key="globalPackagesFolder" value="{Path.Join(root.FullName, "packages")}" /></config>
                  <packageSources><clear /><add key="released" value="{feed}" /></packageSources>
                  <packageSourceMapping><clear /></packageSourceMapping>
                  <fallbackPackageFolders><clear /><add key="machine" value="{packages}" /></fallbackPackageFolders>
                </configuration>
                """);

            var (exitCode, output) = Pack(ReleasedVersion, Unchanged, releasedVersion: null, feed);
            Assert.True(exitCode == 0, output);
        }

        /// <summary>Packs the library with <paramref name="members"/> as <paramref name="version"/>, after the release.</summary>
        internal (int ExitCode, string Output) PackNext(string version, string members, string releasedVersion = ReleasedVersion) =>
            Pack(version, members, releasedVersion, Path.Join(root.FullName, "out"));

        public void Dispose() => root.Delete(recursive: true);

        private (int ExitCode, string Output) Pack(string version, string members, string? releasedVersion, string output)
        {
            var repository = root.CreateSubdirectory(Guid.NewGuid().ToString("N")).FullName;
            var line = version[..version.LastIndexOf('.')];
            MsBuildFixture.CopyRootBuildFiles(repository, versionLines => Regex.Replace(versionLines, @"<ElsaVersion>[^<]+<", $"<ElsaVersion>{line}<"));

            var project = Path.Join(Directory.CreateDirectory(Path.Join(repository, "foundation", "Lib", "src")).FullName, "Fixture.Lib.csproj");
            File.WriteAllText(project, """<Project Sdk="Microsoft.NET.Sdk" />""");
            File.WriteAllText(Path.Join(Path.GetDirectoryName(project), "Lib.cs"), $"namespace Fixture; public static class Lib {{ {members} }}");

            var commit = CommitAll(repository);
            var properties = Path.Join(repository, "package-versions.props");
            File.WriteAllText(properties, $"""
                <Project>
                  <PropertyGroup>
                    <ElsaVersionComputationCommit>{commit}</ElsaVersionComputationCommit>
                  </PropertyGroup>
                  <PropertyGroup Condition="'$(MSBuildProjectName)' == 'Fixture.Lib'">
                    <ElsaComputedPackageVersion>{version}</ElsaComputedPackageVersion>
                    <ElsaInputFingerprint>sha256:{new string('a', 64)}</ElsaInputFingerprint>
                    <ElsaReleasedPackageVersion>{releasedVersion}</ElsaReleasedPackageVersion>
                  </PropertyGroup>
                </Project>
                """);

            return ChildProcess.Dotnet(
                ["pack", project, "-c", "Release", "-o", output, $"-p:CustomBeforeDirectoryBuildProps={properties}", $"-p:RestoreConfigFile={NuGetConfig}", "-nodeReuse:false"],
                repository, TimeSpan.FromMinutes(5));
        }

        private static string CommitAll(string repository)
        {
            Git("init", "--quiet");
            Git("add", "--all");
            Git("commit", "--quiet", "-m", "fixture");
            return Git("rev-parse", "HEAD");

            string Git(params string[] arguments)
            {
                // Isolated from the machine's git configuration: no signing, no hooks, a fixed identity.
                var (exitCode, output) = ChildProcess.Run("git",
                    ["-C", repository, "-c", "commit.gpgsign=false", "-c", "core.hooksPath=.git/no-hooks", "-c", "user.name=Pack Fixture",
                     "-c", "user.email=pack-fixture@example.invalid", .. arguments]);
                Assert.True(exitCode == 0, output);
                return output.Trim();
            }
        }
    }
}
