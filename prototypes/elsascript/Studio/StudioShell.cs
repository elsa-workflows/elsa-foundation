using CShells.DependencyInjection;
using CShells.Features;
using Elsa.Studio.Core.Attributes;
using Elsa.Studio.Hosting;
using System.Net;

namespace Innovation.Studio;

internal static class StudioShell
{
    internal static WebApplication Create(string shellsFile, Action<StudioBuilder>? configure = null, int port = 0)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.WebHost.UseStaticWebAssets();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, port));
        builder.Configuration["Studio:Auth:Enabled"] = "false";
        builder.Configuration["Studio:HostId"] = "elsascript-innovation";
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var studio = builder.AddElsaStudio(options => options.ShellsFile = shellsFile);
        studio.ConfigureShells(shells => shells.WithAssemblies(typeof(ElsaScriptFeature).Assembly));
        configure?.Invoke(studio);
        var app = builder.Build();
        app.Use(async (http, next) =>
        {
            var req = http.Request;
            if (req.Host.Host != "127.0.0.1" || req.Host.Port != http.Connection.LocalPort ||
                (req.Headers.Origin.Count != 0 && req.Headers.Origin != $"http://{req.Host}") ||
                (req.Path.StartsWithSegments("/innovation") && req.Headers["X-ElsaScript"] != "1"))
            {
                http.Response.StatusCode = 403;
                return;
            }
            await next();
        });
        return app;
    }

    internal static async Task ServeAsync(WebApplication app, bool openBrowser, CancellationToken token = default, Action<string>? listening = null)
    {
        app.MapElsaStudio();
        await app.StartAsync(token);
        var url = $"{app.Urls.Single()}/elsascript";
        if (listening == null) Console.WriteLine($"ElsaScript Studio {url}");
        else listening(url);
        if (openBrowser) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        await app.WaitForShutdownAsync(token);
    }
}

[StudioModule("elsascript", "ElsaScript", "navigation", "routes", "http")]
[ShellFeature(name: "ElsaScriptStudio", DisplayName = "ElsaScript")]
public sealed class ElsaScriptFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services) { }
}
