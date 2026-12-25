using System.Text.RegularExpressions;
using Elsa.Versioning.Publisher.Tests.Support;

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

    /// <summary>A source folder that is deleted or moved while its COPY line stays breaks the image, which no pull request builds.</summary>
    [Theory]
    [InlineData("server/apps/Elsa.Workbench.Host/Dockerfile")]
    [InlineData("server/apps/Elsa.Foundation.Host/Dockerfile")]
    [InlineData("studio/src/apps/Elsa.Studio.Workbench.Host/Dockerfile")]
    [InlineData("studio/src/apps/Elsa.Studio.Foundation.Host/Dockerfile")]
    public void Every_repository_path_an_image_copies_exists(string dockerfile)
    {
        var sources = ReadLines(dockerfile)
            .Where(line => line.StartsWith("COPY ", StringComparison.Ordinal) && !line.Contains(" --from=", StringComparison.Ordinal))
            .SelectMany(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..^1])
            .Where(source => !source.StartsWith("--", StringComparison.Ordinal) && !source.Contains('*'))
            .ToArray();

        Assert.NotEmpty(sources);
        Assert.DoesNotContain(sources, source => !Path.Exists(Path.Join(RepositoryRoot.Path, source)));
    }

    /// <summary>The Studio images copy the projects they need by name, so a project that moves has to move in the Dockerfile too.</summary>
    [Theory]
    [InlineData("Elsa.Studio.Workbench.Host")]
    [InlineData("Elsa.Studio.Foundation.Host")]
    public void A_studio_image_copies_every_project_its_host_references(string host)
    {
        var copied = ReadLines($"studio/src/apps/{host}/Dockerfile")
            .Where(line => line.StartsWith("COPY ", StringComparison.Ordinal))
            .SelectMany(line => line.Split(' ')[1..^1])
            .ToArray();
        var projects = new HashSet<string>(StringComparer.Ordinal);
        AddWithReferences($"studio/src/apps/{host}/{host}.csproj");

        Assert.DoesNotContain(projects, project => !copied.Any(folder => project.StartsWith(folder, StringComparison.Ordinal)));

        void AddWithReferences(string project)
        {
            if (!projects.Add(project))
                return;

            var folder = Path.Join(RepositoryRoot.Path, Path.GetDirectoryName(project));
            foreach (Match reference in ProjectReference().Matches(File.ReadAllText(Path.Join(RepositoryRoot.Path, project))))
            {
                var path = Path.GetFullPath(Path.Join(folder, reference.Groups[1].Value.Replace('\\', '/')));
                AddWithReferences(Path.GetRelativePath(RepositoryRoot.Path, path).Replace('\\', '/'));
            }
        }
    }

    [GeneratedRegex("<ProjectReference [^>]*Include=\"([^\"]+)\"")]
    private static partial Regex ProjectReference();

    [GeneratedRegex(@"apt-get install [^&;\n]*\btini\b")]
    private static partial Regex AptInstallsTini();

    private static string[] ReadLines(string repositoryPath) =>
        File.ReadAllText(Path.Join(RepositoryRoot.Path, repositoryPath)).ReplaceLineEndings("\n").Split('\n');
}
