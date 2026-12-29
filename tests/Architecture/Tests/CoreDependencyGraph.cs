using System.Text.Json.Nodes;

namespace Elsa.Architecture.Tests;

/// <summary>Follow NuGet's evaluated edges for one Core project. Keep each route to a forbidden dependency.</summary>
internal static class CoreDependencyGraph
{
    internal static bool AllowsProject(string name) =>
        (name.EndsWith(".Core", StringComparison.Ordinal) || name.EndsWith(".Primitives", StringComparison.Ordinal))
        && !RequiresHostOrProvider(name);

    internal static bool AllowsPackage(string name) =>
        name is "Microsoft.Extensions.Primitives" or "Microsoft.Extensions.Options" ||
        name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)
        && name.EndsWith(".Abstractions", StringComparison.Ordinal) && !RequiresHostOrProvider(name);

    private static bool RequiresHostOrProvider(string name) =>
        name.StartsWith("CShells.", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("Microsoft.AspNetCore.", StringComparison.OrdinalIgnoreCase) ||
        PersistenceProviderNeutralityBoundary.IsConcreteProviderProject(name, string.Empty) ||
        PersistenceProviderNeutralityBoundary.IsConcreteProviderPackage(name);

    internal static string[] Differences(IEnumerable<string> known, IEnumerable<string> actual) =>
    [
        .. actual.Except(known).Order(StringComparer.Ordinal).Select(path => "New " + path),
        .. known.Except(actual).Order(StringComparer.Ordinal).Select(path => "Stale " + path)
    ];

    internal static string[] ReadPaths(string projectPath, JsonObject assets)
    {
        var project = RequireObject(assets["project"], projectPath);
        var frameworks = RequireObject(project["frameworks"], projectPath);
        var targets = RequireObject(assets["targets"], projectPath);
        if (frameworks.Count == 0 || frameworks.Any(framework => !targets.ContainsKey(framework.Key)))
            throw new InvalidDataException($"Incomplete restore targets for {projectPath}.");

        var findings = new List<string>();
        foreach (var (target, graph) in targets)
        {
            var root = $"{projectPath} [{target}]";
            var framework = target.Split('/')[0];
            var inputs = RequireObject(frameworks[framework], root);
            var projectReferences = RequireObject(project["restore"]?["frameworks"]?[framework]?["projectReferences"], root);
            var packages = inputs["dependencies"]?.AsObject() ?? [];
            var references = RequireObject(inputs["frameworkReferences"], root);
            foreach (var (name, _) in references)
                CheckFramework(root, name, findings);

            var nodes = RequireObject(graph, root).ToDictionary(
                entry => entry.Key.Split('/')[0], entry => RequireObject(entry.Value, root), StringComparer.OrdinalIgnoreCase);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (_, reference) in projectReferences)
            {
                var path = reference?["projectPath"]?.GetValue<string>() ?? throw new InvalidDataException($"Missing project path in {root}.");
                Visit(root, Path.GetFileNameWithoutExtension(path.Replace('\\', '/')));
            }
            foreach (var (name, package) in packages)
                Visit(root, name, package?["suppressParent"]?.GetValue<string>() == "All");

            if (visited.Count != nodes.Count)
                throw new InvalidDataException($"Unreachable dependencies in {root} include {nodes.Keys.First(name => !visited.Contains(name))}.");

            void Visit(string parent, string name, bool privatePackage = false)
            {
                var path = $"{parent} -> {name}";
                if (!nodes.TryGetValue(name, out var node) || !visiting.Add(name))
                    throw new InvalidDataException($"Missing or cyclic dependency in {path}.");

                // A shared helper must be traversed from each caller, even after it has been seen.
                visited.Add(name);
                var allowed = node["type"]?.GetValue<string>() switch
                {
                    "project" => AllowsProject(name),
                    "package" => AllowsPackage(name) || privatePackage && OnlyBuildAssets(node),
                    _ => throw new InvalidDataException($"Unknown dependency kind in {path}.")
                };
                if (allowed)
                {
                    CheckRuntimeAssets(path, name, node["runtime"], findings);
                    CheckRuntimeAssets(path, name, node["runtimeTargets"], findings);
                    CheckRuntimeAssets(path, name, node["native"], findings, native: true);
                }
                else
                    findings.Add(path);

                if (node["frameworkReferences"] is { } required)
                    foreach (var dependency in required.AsArray())
                        CheckFramework(path, dependency!.GetValue<string>(), findings);
                if (node["dependencies"] is { } dependencies)
                    foreach (var (child, _) in dependencies.AsObject())
                        Visit(path, child);
                visiting.Remove(name);
            }
        }

        return [.. findings.Order(StringComparer.Ordinal)];
    }

    private static void CheckRuntimeAssets(string parent, string library, JsonNode? assets, List<string> findings, bool native = false)
    {
        if (assets is null)
            return;
        foreach (var (asset, metadata) in assets.AsObject())
        {
            var file = Path.GetFileName(asset.Replace('\\', '/'));
            if (file == "_._")
                continue;
            var managed = !native && metadata?["assetType"]?.GetValue<string>() is null or "runtime"
                && file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            if (!managed || !file.Equals(library + ".dll", StringComparison.OrdinalIgnoreCase))
                findings.Add($"{parent} -> {asset}");
        }
    }

    private static void CheckFramework(string parent, string name, List<string> findings)
    {
        if (name != "Microsoft.NETCore.App")
            findings.Add($"{parent} -> {name}");
    }

    private static bool OnlyBuildAssets(JsonObject node) =>
        node.Count > 1 && node.All(entry => entry.Key is "type" or "build" or "buildMultiTargeting" or "buildTransitive" or "analyzers");

    private static JsonObject RequireObject(JsonNode? node, string path) =>
        node as JsonObject ?? throw new InvalidDataException($"Incomplete restore graph for {path}.");
}
