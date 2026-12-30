using Elsa.Studio.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;

namespace Elsa.Studio.Tests;

/// <summary>
/// Regression guard for ADR 0037: the browser runtime script (<c>/studio-runtime.js</c>) must never expose the backend
/// host management key. The key stays a server-side-only Studio setting the management bridge uses; it must not appear
/// in the browser runtime config — by value or by field — even when it is configured.
/// </summary>
public sealed class StudioRuntimeScriptTests : IAsyncLifetime
{
    private const string ManagementKey = "s3cr3t-management-key";

    // Rendered from the fully-configured surface (management key included) shared by the leak/surface guards below.
    private string _script = null!;

    public async Task InitializeAsync() => _script = await RenderAsync(BuildConfiguration());
    public Task DisposeAsync() => Task.CompletedTask;

    private static async Task<string> RenderAsync(IConfiguration configuration)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production, ContentRootPath = AppContext.BaseDirectory });
        builder.WebHost.UseTestServer();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddConfiguration(configuration);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["CShells:Shells:Default:Features:StudioApi"] = "true" });
        builder.AddElsaStudio(options => options.ShellsFile = null);
        await using var app = builder.Build();
        app.UseElsaStudio();
        app.MapElsaStudio();
        await app.StartAsync();
        using var client = app.GetTestClient();
        return await client.GetStringAsync("/studio-runtime.js");
    }

    private static IConfiguration BuildConfiguration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Studio:BackendBaseUrl"] = "https://backend.example/",
                ["Studio:BackendServerBaseUrl"] = "http://elsa-server:8080",
                ["Studio:HostId"] = "studio-primary",
                ["Studio:Branding:ProductName"] = "Northstar",
                ["Studio:Branding:LogoUrl"] = "/brand.svg",
                ["Studio:Branding:PrivateKey"] = "must-not-serialize",
                ["Studio:Branding:AccentColor"] = "#7a3e9d",
                ["Studio:Appearance:Mode"] = "dark",
                ["Studio:Appearance:Theme"] = "northstar",
                ["Studio:Appearance:IncludeBuiltInThemes"] = "false",
                ["Studio:Appearance:Themes:northstar:Name"] = "Northstar theme",
                ["Studio:Appearance:Themes:northstar:BaseTheme"] = "rose",
                ["Studio:Appearance:Themes:northstar:StylesheetUrl"] = "/branding/northstar.css",
                ["Studio:Appearance:Themes:northstar:PrivateKey"] = "must-not-serialize",
                ["Studio:Dashboard:DefaultRefreshIntervalMinutes"] = "15",
                ["Studio:Dashboard:WidgetTimeoutSeconds"] = "12",
                ["Studio:Dashboard:PinnedWidgetIds:0"] = "attention.queue",
                // Configured server-side — the bridge needs it — but it must never leak into the browser script.
                ["Studio:BackendModuleManagementApiKey"] = ManagementKey,
                ["Studio:Auth:Enabled"] = "true",
                ["Studio:ActivityDefinitions:LocalRecovery:Enabled"] = "true",
                ["Studio:ActivityDefinitions:LocalRecovery:TtlMinutes"] = "90"
            })
            .Build();

    [Fact]
    public void RuntimeScriptDoesNotContainTheManagementKeyValueEvenWhenConfigured()
    {
        Assert.DoesNotContain(ManagementKey, _script);
    }

    [Fact]
    public void RuntimeScriptDoesNotContainTheManagementKeyFieldEvenWhenConfigured()
    {
        // The legacy browser-visible field is gone: neither the field name nor the underlying config key ride along.
        Assert.DoesNotContain("backendModuleManagementApiKey", _script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ManagementApiKey", _script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RuntimeScriptStillEmitsTheNonSecretConfigurationSurface()
    {
        // The removal is surgical: the non-secret surface the shell depends on is unchanged.
        Assert.Contains("window.__ELSA_STUDIO_RUNTIME__", _script);
        Assert.Contains("backendBaseUrl", _script);
        Assert.Contains("https://backend.example/", _script);
        Assert.DoesNotContain("http://elsa-server:8080", _script);
        Assert.Contains("\"enabled\":true", _script);
        Assert.Contains("activityDefinitions", _script);
        Assert.Contains("localRecovery", _script);
        Assert.Contains("\"ttlMinutes\":90", _script);
        Assert.Contains("\"hostId\":\"studio-primary\"", _script);
        Assert.Contains("\"defaultRefreshIntervalMs\":900000", _script);
        Assert.Contains("\"widgetTimeoutMs\":12000", _script);
        Assert.Contains("\"pinnedWidgetIds\":[\"attention.queue\"]", _script);
    }

    [Fact]
    public async Task RuntimeScriptUsesStableDashboardDefaultsWhenConfigurationIsAbsent()
    {
        var script = await RenderAsync(new ConfigurationBuilder().Build());

        Assert.Contains("\"hostId\":\"default\"", script);
        Assert.Contains("\"defaultRefreshIntervalMs\":300000", script);
        Assert.Contains("\"widgetTimeoutMs\":10000", script);
        Assert.Contains("\"pinnedWidgetIds\":[]", script);
    }

    [Fact]
    public void RuntimeScriptAllowListsPublicBrandAndDefaultSettings()
    {
        Assert.Contains("\"productName\":\"Northstar\"", _script);
        Assert.Contains("\"logoUrl\":\"/brand.svg\"", _script);
        Assert.Contains("\"accentColor\":\"#7a3e9d\"", _script);
        Assert.Contains("\"mode\":\"dark\"", _script);
        Assert.Contains("\"theme\":\"northstar\"", _script);
        Assert.Contains("\"includeBuiltInThemes\":false", _script);
        Assert.Contains("""{"name":"Northstar theme","baseTheme":"rose","stylesheetUrl":"/branding/northstar.css","id":"northstar"}""", _script);
        Assert.DoesNotContain("must-not-serialize", _script);
        Assert.DoesNotContain("privateKey", _script);
    }
}
