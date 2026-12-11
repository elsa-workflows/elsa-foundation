using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Elsa.Versioning.Calculator;

/// <summary>Materializes the validated plan's inputs for a later candidate pack operator.</summary>
internal static class CandidatePackInputs
{
    internal const string SolutionName = "Elsa.Server.slnx";
    private static readonly JsonSerializerOptions FilterJson = new() { WriteIndented = true, IndentSize = 2, NewLine = "\n" };

    public static void Write(GitRepository repository, string source, string[] buildProjects, string packProperties,
        string planJson, string outputDirectory, Action recheckRefs, string? offlinePackages)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
            throw new ArgumentException("Supply a new directory for the candidate pack inputs.");

        var checkout = repository.RequireCandidateCheckout(source);
        var physicalCheckout = ResolveDirectory(new DirectoryInfo(checkout));
        var output = new DirectoryInfo(Path.GetFullPath(outputDirectory));
        var suppliedParent = output.Parent ?? throw new ArgumentException("Candidate pack inputs need a parent directory.");
        var parent = ResolveDirectory(suppliedParent);
        var destination = Path.Join(parent, output.Name);
        var relativeDestination = Path.GetRelativePath(physicalCheckout, destination);
        if (!Path.IsPathFullyQualified(relativeDestination) && relativeDestination != ".." &&
            !relativeDestination.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("Candidate pack inputs must be outside the source checkout.");
        if (Path.Exists(destination))
            throw new IOException("The candidate pack inputs directory already exists.");

        var pinnedSolution = repository.ReadBlob($"{source}:{SolutionName}");
        var solutionProjects = ReadSolution(pinnedSolution).Descendants("Project")
            .Select(project => ((string?)project.Attribute("Path"))?.Replace('\\', '/'))
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        var missing = buildProjects.Where(path => !solutionProjects.Contains(path)).ToArray();
        if (missing.Length != 0)
            throw new VersionGateException($"Build roots missing from the pinned {SolutionName}: {string.Join(", ", missing)}.");

        var solutionPath = Path.Join(physicalCheckout, SolutionName);
        RequireMatchingSolution(solutionPath, pinnedSolution);
        recheckRefs();

        var filterPath = Path.GetRelativePath(destination, solutionPath).Replace('\\', '/');
        var callerSolutionDirectory = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(filterPath, output.FullName))!);
        RequireCallerPaths();
        // Stage beside the final directory so the rename makes the complete set visible at once.
        var scratch = Path.Join(parent, ".elsa-candidate-pack-" + Guid.NewGuid().ToString("N"));
        var published = false;
        try
        {
            if (offlinePackages is not null && !OperatingSystem.IsWindows())
                Directory.CreateDirectory(scratch, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            else
                Directory.CreateDirectory(scratch);
            File.WriteAllText(Path.Join(scratch, "candidate-plan.json"), planJson);
            File.WriteAllText(Path.Join(scratch, "candidate-pack.props"), packProperties);
            File.WriteAllText(Path.Join(scratch, "candidate-build.slnf"), RenderFilter(filterPath, buildProjects));

            if (offlinePackages is not null)
            {
                CandidatePackExecution.Run(physicalCheckout, source, pinnedSolution, buildProjects, scratch,
                    ResolveDirectory(new DirectoryInfo(offlinePackages)), RecheckPackInputs);
            }
            RecheckPackInputs();
            Directory.Move(scratch, destination);
            published = true;
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new IOException("Could not write the candidate pack inputs in the supplied scratch directory.", exception);
        }
        finally
        {
            if (!published && Directory.Exists(scratch))
                Directory.Delete(scratch, recursive: true);
        }

        void RequireCallerPaths()
        {
            if (!callerSolutionDirectory.Exists || ResolveDirectory(suppliedParent) != parent ||
                ResolveDirectory(callerSolutionDirectory) != physicalCheckout)
                throw new ArgumentException("The supplied directory alias does not resolve the candidate filter to the pinned solution. Use the actual directory path.");
        }

        void RecheckPackInputs()
        {
            if (repository.RequireCandidateCheckout(source) != checkout)
                throw new VersionGateException("The candidate source checkout moved during materialization.");
            RequireMatchingSolution(solutionPath, pinnedSolution);
            RequireCallerPaths();
            recheckRefs();
        }
    }

    internal static string RenderFilter(string solutionPath, string[] buildProjects) => JsonSerializer.Serialize(new
    {
        solution = new { path = solutionPath.Replace('\\', '/'), projects = buildProjects }
    }, FilterJson) + "\n";

    private static string ResolveDirectory(DirectoryInfo directory)
    {
        if (!directory.Exists)
            throw new DirectoryNotFoundException($"'{directory.FullName}' must be an existing directory.");
        if (directory.Parent is not { } parent)
            return directory.FullName;

        var physical = new DirectoryInfo(Path.Join(ResolveDirectory(parent), directory.Name));
        return physical.ResolveLinkTarget(returnFinalTarget: true) is DirectoryInfo target ? ResolveDirectory(target) : physical.FullName;
    }

    private static XDocument ReadSolution(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            using var reader = XmlReader.Create(stream);
            var solution = XDocument.Load(reader);
            if (solution.Root?.Name != "Solution")
                throw new InvalidOperationException($"{SolutionName} must contain a Solution root.");
            return solution;
        }
        catch (XmlException exception)
        {
            throw new InvalidOperationException($"{SolutionName} is not valid solution XML.", exception);
        }
    }

    internal static void RequireMatchingSolution(string path, byte[] pinnedSolution)
    {
        if (new FileInfo(path).LinkTarget is not null || !File.ReadAllBytes(path).AsSpan().SequenceEqual(pinnedSolution))
            throw new VersionGateException($"The checkout's {SolutionName} must match the solution at the pinned source.");
    }
}
