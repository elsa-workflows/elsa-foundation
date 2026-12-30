using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Xunit;
using static Elsa.Architecture.Tests.RepoPaths;

namespace Elsa.Architecture.Tests;

public sealed partial class ArchitectureGuardTests
{
    /// <summary>
    /// Every guard below is built on <see cref="ProjectFiles"/>, so if that enumeration ever stops seeing a folder,
    /// guards go quietly vacuous instead of red. The expected paths are found from the top folders, deliberately not from
    /// <see cref="ModuleRoots"/>; Studio projects and the connector template are not backend projects.
    /// </summary>
    [Fact]
    public void Project_enumeration_covers_every_backend_project()
    {
        var expected = new[] { "foundation", "engine", "modules", "hosts", "tests" }
            .SelectMany(root => Directory.EnumerateFiles(Path.Join(RepoRoot, root), "*.csproj", SearchOption.AllDirectories))
            .Where(path => !IsGeneratedScratchFile(path) && !HasSegment(RepoRoot, path, "studio") && !HasSegment(RepoRoot, path, "templates"))
            .Select(path => Path.GetRelativePath(RepoRoot, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);

        Assert.Equal(expected, ProjectFiles().Select(project => project.RelativePath).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// A project is found by its name: the folders between <c>src</c> or <c>tests</c> and the project file are parts of the
    /// name, in order, and the last one is the end of it. <c>modules/Http/src/Core/Elsa.Http.Core.csproj</c> is right, and so
    /// is a folder that carries the full name. Fixtures are named after what they stand in for.
    /// </summary>
    [Fact]
    public void Every_project_is_in_folders_named_after_it()
    {
        var misplaced = ProjectFiles()
            .Where(project => project.Name.StartsWith("Elsa", StringComparison.Ordinal) && !HasSegment(RepoRoot, project.FullPath, "Fixtures"))
            .Where(project => !FoldersMatchName(project))
            .Select(project => project.RelativePath)
            .ToArray();

        Assert.True(misplaced.Length == 0, "These folders do not match the name of the project in them:" +
            Environment.NewLine + string.Join(Environment.NewLine, misplaced));
    }

    [Fact]
    public void Shared_persistence_resolution_does_not_depend_on_feature_assemblies()
    {
        var policy = Path.Combine(RepoRoot, "foundation", "Persistence", "src", "EntityFrameworkCore");
        var project = XDocument.Load(Path.Join(policy, "Elsa.Persistence.EntityFrameworkCore.csproj"));
        // These references are shared contracts and infrastructure, with no feature assembly: Elsa.Primitives, the root of the Line A contract baseline,
        // holds the write refusal's persistence-agnostic base that the domain APIs answer, and
        // Elsa.Persistence.Schema is the EF-free schema-family surface; Persistence.Core adds shared source contracts.
        // Serialization.Core supplies ADR 0091's shared baseline for tooling/finalization JSON (spec 1207).
        Assert.Equal(
            new[] { @"..\..\..\Primitives\src\Primitives\Elsa.Primitives.csproj", @"..\Schema\Elsa.Persistence.Schema.csproj", "../Core/Elsa.Persistence.Core.csproj", "../../../Serialization/src/Core/Elsa.Serialization.Core.csproj" },
            project.Descendants("ProjectReference").Select(reference => reference.Attribute("Include")?.Value ?? string.Empty));
        Assert.DoesNotContain(project.Descendants("PackageReference"), reference =>
            (reference.Attribute("Include")?.Value ?? string.Empty).StartsWith("Elsa.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("foundation/Modularity/src/Core/Elsa.Modularity.Core.csproj")]
    [InlineData("foundation/Modularity/src/Nuplane/Elsa.Modularity.Nuplane.csproj")]
    [InlineData("hosts/src/Cli/Worker/Elsa.Cli.Worker.csproj")]
    public void Neutral_activation_and_tooling_projects_have_no_entity_framework_dependency(string projectPath)
    {
        var project = XDocument.Load(Path.Join(RepoRoot, projectPath));
        var efReferences = project.Descendants()
            .Where(element => element.Name.LocalName is "ProjectReference" or "PackageReference")
            .Select(element => element.Attribute("Include")?.Value)
            .OfType<string>()
            .Where(reference => reference.Contains("EntityFramework", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Assert.True(efReferences.Length == 0,
            $"{projectPath} must remain EF-free: {string.Join(", ", efReferences)}");
    }

    [Fact]
    public void Active_project_and_solution_references_resolve_to_existing_projects()
    {
        var missing = new List<string>();

        // ProjectFiles intentionally covers the source/test domain tree used by the architecture
        // conventions. The benchmark project files this guard also walked were deleted when
        // performance measurement was retired (#1668).
        foreach (var project in ProjectFiles())
        {
            foreach (var path in ProjectGraph.ReferencedProjectPaths(project.FullPath).Where(path => !File.Exists(path)))
                missing.Add($"{project.RelativePath} -> {Path.GetRelativePath(RepoRoot, path).Replace(Path.DirectorySeparatorChar, '/')}");
        }

        foreach (var solutionProject in SolutionProjects())
        {
            var path = Path.Combine(RepoRoot, solutionProject.Path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
                missing.Add($"Elsa.Server.slnx -> {solutionProject.Path}");
        }

        Assert.True(
            missing.Count == 0,
            "Every active ProjectReference and solution project must resolve to a checked-in project. " +
            "Missing entries would otherwise be downgraded to MSB9008 warnings:" +
            Environment.NewLine + string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void Solution_folders_are_the_folders_on_disk()
    {
        var expected = ProjectFiles().Select(project => (project.RelativePath, Folder: $"/{ParentOf(ParentOf(project.RelativePath))}/"));
        var actual = SolutionProjects().ToDictionary(project => project.Path, project => project.Folder, StringComparer.Ordinal);
        var mismatches = expected
            .Where(project => actual.GetValueOrDefault(project.RelativePath) != project.Folder)
            .Select(project => $"{project.RelativePath}: expected {project.Folder}, actual {actual.GetValueOrDefault(project.RelativePath) ?? "<missing>"}")
            .ToArray();

        Assert.True(mismatches.Length == 0, string.Join(Environment.NewLine, mismatches));
    }

    [Fact]
    public void Core_projects_do_not_reference_implementation_projects()
    {
        var violations = ProjectFiles()
            .Where(project => project.Name.EndsWith(".Core", StringComparison.Ordinal))
            .SelectMany(project => ProjectReferences(project)
                .Where(reference => !CoreDependencyGraph.AllowsProject(reference.Name))
                .Select(reference => $"{project.Name} -> {reference.Name}"))
            .ToList();

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Core_projects_do_not_reference_heavy_packages()
    {
        var violations = ProjectFiles()
            .Where(project => project.Name.EndsWith(".Core", StringComparison.Ordinal))
            .SelectMany(project => PackageReferences(project)
                .Where(package => !CoreDependencyGraph.AllowsPackage(package))
                .Select(package => $"{project.Name} -> {package}"))
            .ToList();

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData("Release")]
    [InlineData("Debug")]
    public void Core_projects_remove_web_dependencies_without_introducing_other_paths(string configuration)
    {
        // Remove this exact path with the HTTP migration. Each configuration must prove its own closure.
        string[] known = ["modules/Http/src/Core/Elsa.Http.Core.csproj [net10.0] -> Microsoft.AspNetCore.App"];
        var projects = ProjectFiles().Where(project => ModuleRoots.IsProductionPath(project.RelativePath)
            && project.Name.EndsWith(".Core", StringComparison.Ordinal));
        var paths = new List<string>();
        foreach (var project in projects)
        {
            var directory = Path.GetDirectoryName(project.FullPath)!;
            var assets = configuration == "Release"
                ? Path.Join(directory, "obj", "project.assets.json")
                : Path.Join(directory, "obj", "ef-guard", configuration, "project.assets.json");
            if (!File.Exists(assets))
                throw new InvalidDataException($"Missing {configuration} assets for {project.RelativePath}. Run tools/architecture/restore-ci-project-graph.sh.");

            var graph = JsonNode.Parse(File.ReadAllText(assets))!.AsObject();
            Assert.Equal(project.FullPath, graph["project"]!["restore"]!["projectPath"]!.GetValue<string>());
            paths.AddRange(CoreDependencyGraph.ReadPaths(project.RelativePath, graph));
        }

        Assert.Empty(CoreDependencyGraph.Differences(known, paths));
    }

    [Fact]
    public void In_scope_persistence_contract_projects_remain_free_of_concrete_provider_dependencies()
    {
        var projects = ProjectFiles().ToArray();
        var projectsByName = projects.ToDictionary(project => project.Name, StringComparer.Ordinal);
        var missing = PersistenceProviderNeutralityBoundary.ProjectNames
            .Where(projectName => !projectsByName.ContainsKey(projectName))
            .ToArray();
        Assert.True(missing.Length == 0, "Missing provider-neutral persistence projects: " + string.Join(", ", missing));

        var violations = PersistenceProviderNeutralityBoundary.ProjectNames
            .Select(projectName => projectsByName[projectName])
            .SelectMany(project => ReachableProjects(project)
                .Where(reached => PersistenceProviderNeutralityBoundary.IsConcreteProviderProject(reached.Name, reached.RelativePath))
                .Select(reached => $"{project.RelativePath} reaches concrete provider project {reached.RelativePath}")
                .Concat(ReachableProjects(project).Prepend(project)
                    .SelectMany(PackageReferences)
                    .Where(PersistenceProviderNeutralityBoundary.IsConcreteProviderPackage)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(package => $"{project.RelativePath} reaches concrete provider package {package}")))
            .ToList();

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Elsa_primitives_has_no_external_package_references()
    {
        var primitives = ProjectFiles().Single(x => x.Name == "Elsa.Primitives");

        Assert.Empty(PackageReferences(primitives));
    }

    [Fact]
    public void Runtime_projects_do_not_add_design_references()
    {
        var violations = ProjectFiles()
            .Where(IsRuntimeProject)
            .SelectMany(project => ProjectReferences(project)
                .Where(reference =>
                    reference.Name.StartsWith("Elsa.Workflows.Design.", StringComparison.Ordinal) ||
                    reference.Name.StartsWith("Elsa.Activities.Design.", StringComparison.Ordinal))
                .Select(reference => $"{project.Name} -> {reference.Name}"))
            .ToList();

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Runtime_projects_do_not_reference_elsa3_compatibility_projects()
    {
        var violations = ProjectFiles()
            .Where(IsRuntimeProject)
            .SelectMany(project => ProjectReferences(project)
                .Where(reference => reference.Name.StartsWith("Elsa3.", StringComparison.Ordinal))
                .Select(reference => $"{project.Name} -> {reference.Name}"))
            .ToList();

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Docker_reference_shell_enables_graph_authoring_with_activity_design()
    {
        var path = Path.Combine(RepoRoot, "docker", "compose", "elsa-workbench.shells.json");
        var features = ReadDefaultShellFeatures(path);

        Assert.True(features.ContainsKey("ActivitiesDesignApi"));
        Assert.True(features.ContainsKey("ActivitiesGraphDesign"));
    }

    [Fact]
    public void Docker_reference_shell_inlines_the_entity_framework_modules()
    {
        var path = Path.Combine(RepoRoot, "docker", "compose", "elsa-workbench.shells.json");
        var features = ReadDefaultShellFeatures(path);

        foreach (var feature in new[]
                 {
                     "WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence",
                     "WorkflowsRuntimePublicationEntityFrameworkCorePersistence",
                     "WorkflowsRuntimeTestScopeEntityFrameworkCorePersistence",
                     "ActivitiesDesignEntityFrameworkCore",
                     "WorkflowsDesignEntityFrameworkCore",
                     "WorkflowsPublishingEntityFrameworkCore",
                     "DiagnosticsOpenTelemetryEntityFrameworkCore",
                     "DiagnosticsStructuredLogsEntityFrameworkCore",
                     "SecretsEntityFrameworkCore",
                     "WorkflowsDashboardPortfolioEntityFrameworkCore"
                 })
        {
            Assert.True(features.ContainsKey(feature), $"Docker shell must explicitly enable {feature}.");
        }

        // One key selects the provider of every module, and each resolves ConnectionStrings:Elsa, which docker-compose.yml supplies.
        Assert.Equal("PostgreSql", EfHostProvider.Read(new ConfigurationBuilder().AddJsonFile(path).Build()));
    }

    [Fact]
    public void Server_Dockerfile_restores_ReadyToRun_packages_before_no_restore_publish()
    {
        var dockerfile = File.ReadAllText(Path.Combine(RepoRoot, "hosts/src", "Elsa.Workbench.Host", "Dockerfile"));
        var restoreStart = dockerfile.IndexOf("    && dotnet restore ", StringComparison.Ordinal);
        var publishStart = dockerfile.IndexOf("    && dotnet publish ", StringComparison.Ordinal);

        Assert.True(restoreStart >= 0, "The server Dockerfile must contain a dotnet restore command.");
        Assert.True(publishStart > restoreStart, "The server Dockerfile must restore before publishing.");

        var restoreCommand = dockerfile[restoreStart..publishStart];
        var publishCommand = dockerfile[publishStart..];
        Assert.Contains("-p:PublishReadyToRun=true", restoreCommand, StringComparison.Ordinal);
        Assert.Contains("--no-restore", publishCommand, StringComparison.Ordinal);
        Assert.Contains("-p:PublishReadyToRun=true", publishCommand, StringComparison.Ordinal);
    }

    [Fact]
    public void Docker_reference_shell_enables_the_publish_engine_alongside_its_transport()
    {
        var features = ReadDefaultShellFeatures(Path.Combine(RepoRoot, "docker", "compose", "elsa-workbench.shells.json"));

        Assert.True(features.ContainsKey("WorkflowsPublishingApi"));
        Assert.True(features.ContainsKey("WorkflowsPublishing"));
    }

    [Fact] // No project in the activity-construction runtime path references any Design project.
    public void Activity_construction_runtime_path_has_no_design_reference() =>
        AssertNoForbiddenProjectReferences(
            [
                "Elsa.Activities.Core",
                "Elsa.Activities.Primitives",
                "Elsa.Activities.Graph.Runtime",
                "Elsa.Activities.DispatchWorkflow.Runtime",
            ],
            IsDesignReference);

    [Fact]
    public void Classic_runtime_projects_are_absent()
    {
        string[] retired =
        [
            "Elsa.Activities.Runtime",
            "Elsa.Activities.Testing",
            "Elsa.Workflows.Runtime",
            "Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore",
            "Elsa.Workflows.Runtime.Resumption",
            "Elsa.Workflows.Runtime.Scheduling",
        ];
        // ADR 0101 reuses the package name for a contract-only kit in the source tree.
        var active = ProjectFiles()
            .Where(project => project.RelativePath != "modules/Activities/src/Testing/Elsa.Activities.Testing.csproj")
            .Select(project => project.Name);
        Assert.Empty(retired.Intersect(active, StringComparer.Ordinal));
    }

    [Fact]
    public void Activity_contract_has_no_dependencies_on_the_engine_or_its_hosts()
    {
        var contract = ProjectFiles().Single(project => project.Name == "Elsa.Activities.Core");
        var reachable = ReachableProjects(contract).ToArray();
        Assert.All(reachable, project => Assert.Equal("Elsa.Primitives", project.Name));
        Assert.All(reachable, project => Assert.Empty(PackageReferences(project)));
        const string dependencyInjection = "Microsoft.Extensions.DependencyInjection.Abstractions";
        Assert.All(PackageReferences(contract), package => Assert.Equal(dependencyInjection, package));

        var lockFile = Path.Combine(Path.GetDirectoryName(contract.FullPath)!, "packages.lock.json");
        var targets = JsonNode.Parse(File.ReadAllText(lockFile))!["dependencies"]!.AsObject();
        Assert.All(targets, target => Assert.All(target.Value!.AsObject(),
            package => Assert.Contains(package.Key, new[] { "elsa.primitives", "Microsoft.CodeAnalysis.PublicApiAnalyzers", dependencyInjection })));
    }

    [Fact]
    public void Engine_does_not_depend_on_activity_implementation_packages()
    {
        var projects = ProjectFiles().ToDictionary(project => project.Name, StringComparer.Ordinal);
        string[] engineProjects =
        [
            "Elsa.Workflows.Runtime.Core",
            "Elsa.Workflows.Engine",
            "Elsa.Workflows.Engine.Core",
            "Elsa.Workflows.Engine.Hosting",
            "Elsa.Workflows.Engine.Model",
            "Elsa.Workflows.Engine.Persistence.EntityFrameworkCore",
            "Elsa.Workflows.Engine.Persistence.Server",
            "Elsa.Workflows.Engine.Persistence.Sqlite",
            "Elsa.Workflows.Engine.Serving",
            "Elsa.Workflows.Runtime.Api"
        ];
        var violations = engineProjects.Select(name => projects[name])
            .SelectMany(root => ReachableProjects(root).Prepend(root)
                .SelectMany(project => PackageReferences(project).Prepend(project.Name))
                .Where(dependency => dependency.StartsWith("Elsa.Activities.", StringComparison.OrdinalIgnoreCase) &&
                    !dependency.Equals("Elsa.Activities.Core", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(dependency => $"{root.Name} reaches {dependency}"))
            .ToArray();

        Assert.True(violations.Length == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Dispatch_workflow_modules_preserve_runtime_design_and_transport_boundaries()
    {
        var projects = ProjectFiles().ToDictionary(project => project.Name, StringComparer.Ordinal);
        var runtime = projects["Elsa.Activities.DispatchWorkflow.Runtime"];
        var design = projects["Elsa.Activities.DispatchWorkflow.Design"];

        Assert.Equal(["Elsa.Activities.Core", "Elsa.Serialization.Core"], ProjectReferences(runtime).Select(reference => reference.Name));
        Assert.DoesNotContain(PackageReferences(runtime), package => package.Contains("MassTransit", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(PackageReferences(design), package => package.Contains("MassTransit", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(PackageReferences(runtime), package => package.Contains("Broker", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(PackageReferences(design), package => package.Contains("Broker", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(PackageReferences(runtime), package => package.Contains("ServiceBus", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(PackageReferences(design), package => package.Contains("ServiceBus", StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // The seam's feature projects do not reference one another.
    public void Activity_construction_feature_projects_do_not_reference_each_other()
    {
        string[] featureProjects =
        [
            "Elsa.Activities.Primitives",
            "Elsa.Activities.Graph.Runtime",
            "Elsa.Activities.Graph.Design",
            "Elsa.Activities.Design.Reconciliation.Clr",
        ];
        var featureSet = featureProjects.ToHashSet(StringComparer.Ordinal);

        // Scoped to cross-references *among* the seam features. A new seam feature must be added
        // to this list to be covered — the check under-covers silently as the seam grows.
        AssertNoForbiddenProjectReferences(featureProjects, reference => featureSet.Contains(reference.Name));
    }

    // Shared skeleton for the two project-reference facts above: verify every named project exists,
    // then assert none of them declares a <ProjectReference> the predicate forbids. Only DIRECT edges are
    // checked — transitive pulls are the reference graph's own concern (and, for the runtime side, are also
    // covered by Runtime_projects_do_not_add_design_references, which spans every runtime project).
    private static void AssertNoForbiddenProjectReferences(string[] projectNames, Func<ProjectInfo, bool> isForbidden)
    {
        var nameSet = projectNames.ToHashSet(StringComparer.Ordinal);
        var found = ProjectFiles().Where(p => nameSet.Contains(p.Name)).ToList();

        var missing = nameSet.Except(found.Select(p => p.Name)).ToList();
        Assert.True(missing.Count == 0, "Missing expected projects: " + string.Join(", ", missing));

        var violations = found
            .SelectMany(project => ProjectReferences(project)
                .Where(isForbidden)
                .Select(reference => $"{project.Name} -> {reference.Name}"))
            .ToList();

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Projects_do_not_declare_duplicate_project_references()
    {
        var violations = ProjectFiles()
            .SelectMany(project => XDocument.Load(project.FullPath)
                .Descendants("ProjectReference")
                .Select(x => x.Attribute("Include")?.Value)
                .OfType<string>()
                .Select(include => include.Replace('\\', '/'))
                .GroupBy(include => include, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => $"{project.Name}: duplicate ProjectReference {group.Key}"))
            .ToList();

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void Legacy_activity_factory_and_constructor_registry_are_absent()
    {
        string[] removedPaths =
        [
            "modules/Activities/src/Runtime/Elsa.Activities.Runtime/Services/ActivityFactory.cs",
            "modules/Activities/src/Runtime/Elsa.Activities.Runtime/Services/ActivityConstructorRegistry.cs",
            "modules/Activities/src/Runtime/Core/Contracts/IActivityFactory.cs",
            "modules/Activities/src/Runtime/Core/Contracts/IActivityConstructor.cs",
            "modules/Activities/src/Runtime/Core/Contracts/IActivityConstructorRegistry.cs"
        ];
        var violations = removedPaths.Where(relativePath =>
            File.Exists(Path.Combine(RepoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar))));
        Assert.Empty(violations);
    }

    private static bool IsDesignReference(ProjectInfo reference) =>
        reference.Name.StartsWith("Elsa.", StringComparison.Ordinal) &&
        reference.Name.Contains(".Design", StringComparison.Ordinal);

    // Older hosts could leave workspace projects under their content root. Those files are user data.
    private static bool IsGeneratedScratchFile(string filePath) =>
        filePath.Replace(Path.DirectorySeparatorChar, '/').Contains("/extension-builder/projects/", StringComparison.Ordinal);

    private static bool IsRuntimeProject(ProjectInfo project) =>
        project.Name == "Elsa.Workflows.Runtime"
        || project.Name.StartsWith("Elsa.Workflows.Runtime.", StringComparison.Ordinal)
        || project.Name == "Elsa.Activities.Runtime"
        || project.Name.StartsWith("Elsa.Activities.Runtime.", StringComparison.Ordinal)
        || project.Name == "Elsa.Activities.Graph.Runtime";

    /// <summary>Every backend project, production and test alike.</summary>
    private static IEnumerable<ProjectInfo> ProjectFiles() =>
        ModuleRoots.Resolve(RepoRoot, ModuleRoots.All)
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.csproj", SearchOption.AllDirectories))
            .Where(file => !IsGeneratedScratchFile(file))
            .Select(file => ProjectInfo.From(RepoRoot, file));

    private static IEnumerable<SolutionProjectInfo> SolutionProjects()
    {
        var solution = XDocument.Load(Path.Combine(RepoRoot, "Elsa.Server.slnx"));
        foreach (var folder in solution.Descendants("Folder"))
        {
            var folderName = folder.Attribute("Name")?.Value;
            if (folderName is null)
                continue;

            foreach (var project in folder.Elements("Project"))
            {
                var path = project.Attribute("Path")?.Value;
                if (path is not null)
                    yield return new SolutionProjectInfo(folderName, path.Replace('\\', '/'));
            }
        }
    }

    private static IEnumerable<ProjectInfo> ProjectReferences(ProjectInfo project) =>
        ProjectGraph.ReferencedProjectPaths(project.FullPath).Select(path => ProjectInfo.From(RepoRoot, path));

    private static IEnumerable<ProjectInfo> ReachableProjects(ProjectInfo root)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal) { root.FullPath };
        var pending = new Stack<ProjectInfo>(ProjectReferences(root));
        while (pending.TryPop(out var project))
        {
            if (!visited.Add(project.FullPath))
                continue;

            yield return project;
            foreach (var reference in ProjectReferences(project))
                pending.Push(reference);
        }
    }

    private static IEnumerable<string> PackageReferences(ProjectInfo project)
    {
        var document = XDocument.Load(project.FullPath);
        return document.Descendants("PackageReference")
            .Where(x => !IsBuildTimeOnlyReference(x))
            .Select(x => x.Attribute("Include")?.Value)
            .OfType<string>();
    }

    private static bool IsBuildTimeOnlyReference(XElement reference)
    {
        var attribute = reference.Attribute("PrivateAssets")?.Value;
        if (string.Equals(attribute, "all", StringComparison.OrdinalIgnoreCase))
            return true;

        var child = reference.Elements("PrivateAssets").FirstOrDefault()?.Value;
        return string.Equals(child, "all", StringComparison.OrdinalIgnoreCase);
    }

    private static JsonObject ReadDefaultShellFeatures(string path)
    {
        var document = JsonNode.Parse(File.ReadAllText(path))?.AsObject()
            ?? throw new InvalidOperationException($"{Path.GetFileName(path)} is not a JSON object.");

        return document["CShells"]?["Shells"]?["default"]?["Features"] as JsonObject
            ?? throw new InvalidOperationException($"{Path.GetFileName(path)} must contain CShells.Shells.default.Features.");
    }

    private static bool FoldersMatchName(ProjectInfo project)
    {
        var folders = ParentOf(project.RelativePath).Split('/').SkipWhile(folder => folder is not ("src" or "tests")).Skip(1).ToArray();
        if (folders is [.., var last] && last == project.Name)
            return true;

        var rest = project.Name;
        foreach (var folder in folders)
        {
            var found = $".{rest}.".IndexOf($".{folder}.", StringComparison.Ordinal);
            if (found < 0)
                return false;
            rest = rest[Math.Min(found + folder.Length + 1, rest.Length)..];
        }

        return folders.Length > 0 && project.Name.EndsWith($".{folders[^1]}", StringComparison.Ordinal);
    }

    private static string ParentOf(string path) => path[..path.LastIndexOf('/')];

    private sealed record ProjectInfo(string Name, string FullPath, string RelativePath)
    {
        public static ProjectInfo From(string repoRoot, string fullPath)
        {
            var normalizedFullPath = Path.GetFullPath(fullPath);
            return new ProjectInfo(
                Path.GetFileNameWithoutExtension(normalizedFullPath),
                normalizedFullPath,
                Path.GetRelativePath(repoRoot, normalizedFullPath).Replace(Path.DirectorySeparatorChar, '/'));
        }
    }

    private sealed record SolutionProjectInfo(string Folder, string Path);
}

// Provider-neutral persistence contract projects must never gain a declared or transitive edge to a
// concrete provider (EF Core or a database driver). The resolved
// project.assets.json check that used to accompany it went away with the EF surface ratchet.
internal static class PersistenceProviderNeutralityBoundary
{
    public static IReadOnlyList<string> ProjectNames { get; } =
    [
        "Elsa.Actors",
        "Elsa.Workflows.Engine",
        "Elsa.Workflows.Runtime.Core",
        "Elsa.Foundation.Identity.Core",
        "Elsa.Foundation.Identity",
        "Elsa.Secrets.Core",
        "Elsa.Connections.Core"
    ];

    public static bool IsConcreteProviderPackage(string packageName) =>
        packageName.Contains("EntityFrameworkCore", StringComparison.OrdinalIgnoreCase) ||
        IsPackageFamily(packageName, "Microsoft.Data.Sqlite") ||
        IsPackageFamily(packageName, "SQLitePCLRaw") ||
        IsPackageFamily(packageName, "Microsoft.Data.SqlClient") ||
        IsPackageFamily(packageName, "System.Data.SqlClient") ||
        packageName.StartsWith("MySqlConnector", StringComparison.OrdinalIgnoreCase) ||
        packageName.StartsWith("MySql.Data", StringComparison.OrdinalIgnoreCase) ||
        IsPackageFamily(packageName, "Npgsql");

    public static bool IsConcreteProviderProject(string projectName, string relativePath) =>
        HasProviderMarker(projectName) || HasProviderMarker(relativePath);

    private static bool IsPackageFamily(string packageName, string family) =>
        packageName.Equals(family, StringComparison.OrdinalIgnoreCase) ||
        packageName.StartsWith(family + ".", StringComparison.OrdinalIgnoreCase);

    private static bool HasProviderMarker(string value) =>
        value.Contains(".EFCore", StringComparison.OrdinalIgnoreCase) ||
        value.Contains(".EntityFrameworkCore", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("/EFCore/", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("/EntityFrameworkCore/", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("/Sqlite/", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("/SqlServer/", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("/PostgreSql/", StringComparison.OrdinalIgnoreCase);
}
