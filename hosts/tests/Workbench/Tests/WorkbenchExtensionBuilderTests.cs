using System.Net;
using Xunit;

namespace Elsa.Workbench.Tests;

public sealed class WorkbenchExtensionBuilderTests
{
    [Fact]
    public async Task Legacy_configuration_cannot_enable_extension_builder_routes()
    {
        const string workspace = "extension-builder";
        const string file = "existing-workspace.txt";
        var shell = WorkbenchShell.Development with
        {
            Settings = new Dictionary<string, string>
            {
                ["Elsa:ExtensionBuilder:Enabled"] = "true",
                ["Elsa:ExtensionBuilder:StoragePath"] = workspace
            }
        };
        await using var workbench = await WorkbenchProcess.StartAsync(shell, contentRoot =>
        {
            var storage = Directory.CreateDirectory(Path.Combine(contentRoot, workspace));
            File.WriteAllText(Path.Combine(storage.FullName, file), "existing workspace data");
        });

        using var response = await workbench.ManagementClient.GetAsync("/_elsa/extension-builder/capabilities");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("existing workspace data", File.ReadAllText(Path.Combine(workbench.ContentRoot, workspace, file)));
    }
}
