using System.Text.RegularExpressions;

namespace Elsa.Versioning.Publisher.Tests;

/// <summary>
/// The host images run their .NET host under an init process, not as PID 1 (#2128). With <c>dotnet</c> as PID 1 a
/// container whose startup failed fatally did not exit (#2084), so an orchestrator saw "running" instead of a crash
/// loop. CI builds no image on a pull request (#2751), so these tests read the Dockerfiles; the
/// <c>docker run</c> check in <c>docs/docker.md</c> proves the built image.
/// </summary>
public sealed partial class HostImageDockerfileTests
{
    public static TheoryData<string, string> HostImages => new()
    {
        { "server/apps/Elsa.Workbench.Host/Dockerfile", "Elsa.Workbench.Host.dll" },
        { "server/apps/Elsa.Foundation.Host/Dockerfile", "Elsa.Foundation.Host.dll" },
    };

    public static TheoryData<string> HostImageDockerfiles => new()
    {
        "server/apps/Elsa.Workbench.Host/Dockerfile",
        "server/apps/Elsa.Foundation.Host/Dockerfile",
    };

    [Theory]
    [MemberData(nameof(HostImages))]
    public void The_image_starts_its_host_under_tini(string dockerfile, string hostAssembly)
    {
        var entrypoints = ReadLines(dockerfile).Where(line => line.StartsWith("ENTRYPOINT ", StringComparison.Ordinal)).ToArray();

        // A profile image built on top of the Foundation host image inherits this entry point, so there must be exactly one.
        var entrypoint = Assert.Single(entrypoints);
        Assert.Equal($"ENTRYPOINT [\"tini\", \"--\", \"dotnet\", \"{hostAssembly}\"]", entrypoint);
    }

    [Theory]
    [MemberData(nameof(HostImageDockerfiles))]
    public void The_runtime_stage_installs_the_tini_package(string dockerfile)
    {
        // The last stage is the runtime image. Join its backslash-continued lines so a multi-line RUN reads as one command.
        var runtimeStage = string.Join('\n', ReadLines(dockerfile)).Split("\nFROM ").Last();
        var commands = runtimeStage.Replace("\\\n", " ");

        Assert.Matches(AptInstallsTini(), commands);
    }

    [GeneratedRegex(@"apt-get install [^&;\n]*\btini\b")]
    private static partial Regex AptInstallsTini();

    private static string[] ReadLines(string repositoryPath) =>
        File.ReadAllText(Path.Join(RepositoryRoot(), repositoryPath)).ReplaceLineEndings("\n").Split('\n');

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Join(directory.FullName, "Elsa.Server.slnx")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("Could not locate the repository root.");
    }
}
