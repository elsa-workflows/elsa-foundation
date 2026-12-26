using System.Net;
using Xunit;

namespace Elsa.Workbench.Tests;

public sealed class WorkbenchExtensionBuilderTests
{
    [Fact]
    public async Task Legacy_configuration_cannot_enable_extension_builder_routes()
    {
        var shell = WorkbenchShell.Development with
        {
            Settings = new Dictionary<string, string>
            {
                ["Elsa:ExtensionBuilder:Enabled"] = "true"
            }
        };
        await using var workbench = await WorkbenchProcess.StartAsync(shell);

        using var response = await workbench.ManagementClient.GetAsync("/_elsa/extension-builder/capabilities");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
