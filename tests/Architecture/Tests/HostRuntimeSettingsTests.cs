using System.Xml.Linq;
using Xunit;
using static Elsa.Architecture.Tests.RepoPaths;

namespace Elsa.Architecture.Tests;

/// <summary>A host without the shared runtime settings still works, only much slower with large workflow values, so no other test would notice.</summary>
public sealed class HostRuntimeSettingsTests
{
    [Fact]
    public void Every_web_host_has_the_shared_runtime_settings()
    {
        var hosts = Directory.EnumerateDirectories(Path.Join(RepoRoot, "hosts", "src"))
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.csproj"))
            .Select(path => (Name: Path.GetFileNameWithoutExtension(path), Project: XDocument.Load(path).Root!))
            .Where(host => host.Project.Attribute("Sdk")?.Value == "Microsoft.NET.Sdk.Web")
            .ToArray();

        Assert.NotEmpty(hosts);
        Assert.All(hosts, host => Assert.Contains(host.Project.Elements("Import"),
            import => import.Attribute("Project")!.Value.EndsWith("../RuntimeSettings.targets", StringComparison.Ordinal)));
    }
}
