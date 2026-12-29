using CShells.DependencyInjection;
using CShells.Features;
using Elsa.Studio.Core.Attributes;
using Elsa.Studio.Hosting;
using Elsa.Studio.Hosting.Themes;
using ElsaScript;
using ElsaScript.Invoices;
using ElsaScript.Hosting;
using Innovation;
using Innovation.Studio;
using System.Net;
using System.Text.Json;

if (args is ["--install", var state, var package, var entryId, var digest])
{
    try
    {
        await PackageInstaller.InstallAsync(state, package, entryId, digest);
        return 0;
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine(exception.Message);
        return 1;
    }
}

var openBrowser = args.LastOrDefault() == "--open";
if (openBrowser) args = args[..^1];
if (args.Length < 2 || args[0] is not ("--folder" or "--package" or "--runs" or "--host") ||
    args.Length > 3 || (args.Length == 3 && (args[0] is not ("--folder" or "--host") || args[2] != "--write")))
{
    Console.Error.WriteLine("Use --host DIR [--write], --folder DIR [--write], --package FILE.elsapack or --runs INSPECTION_DIRECTORY. Append --open to open your browser.");
    return 2;
}

if (args[0] == "--host")
{
    var root = Path.GetFullPath(args[1]);
    await DemoHost.RunAsync(Path.Combine(root, ".elsa-runtime"), live =>
        DemoHost.RunAsync(Path.Combine(root, ".elsa-drafts"), drafts => ServeAsync(live, drafts),
            CancellationToken.None), CancellationToken.None);
}
else await ServeAsync(null, null);
return 0;

async Task ServeAsync(IServiceScopeFactory? factory, IServiceScopeFactory? drafts)
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
    builder.WebHost.UseStaticWebAssets();
    builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
    builder.Configuration["Studio:Auth:Enabled"] = "false";
    builder.Configuration["Studio:HostId"] = "elsascript-innovation";
    builder.Logging.SetMinimumLevel(LogLevel.Warning);
    var studio = builder.AddElsaStudio();
    studio.ConfigureShells(shells => shells.WithAssemblies(typeof(ElsaScriptFeature).Assembly));
    studio.AddElsaStudioThemes();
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
        try { await next(); }
        catch (Exception e) when (req.Path.StartsWithSegments("/innovation") && !http.Response.HasStarted &&
            e is ArgumentException or IOException or InvalidOperationException or JsonException or UnauthorizedAccessException or InvalidDataException or ScriptError)
        {
            http.Response.StatusCode = e switch { RevisionConflict => 409, PreviewChanged => 412, _ => 400 };
            await http.Response.WriteAsJsonAsync(new { error = e.Message, line = (e as ScriptError)?.At.Line });
        }
    });
    app.UseElsaStudio();
    var api = app.MapGroup("/innovation");
    if (args[0] == "--runs")
    {
        var location = Path.GetFullPath(args[1]);
        api.MapGet("/files", () => new { inspection = true });
        api.MapGet("/history", () => RunSnapshots.Read(location));
    }
    else
    {
        var workspace = new Workspace(Path.GetFullPath(args[1]), args[0] == "--package", args.Length == 3, factory != null);
        api.MapGet("/files", workspace.List);
        api.MapGet("/template", () =>
        {
            using var reader = new StreamReader(typeof(ElsaScriptFeature).Assembly.GetManifestResourceStream("ReleaseTemplate")!);
            return new { source = reader.ReadToEnd() };
        });
        api.MapGet("/file", (string name) => workspace.Read(name));
        api.MapPost("/save", (SaveRequest req) => workspace.Save(req));
        if (factory != null) api.MapConnected(factory, drafts!, workspace);
        else
        {
            var language = new LanguageService(Contracts.Create());
            api.MapPost("/language", (ToolRequest req) => language.Query(req.Source, req.Position));
            api.MapPost("/format", (ToolRequest req) => new { source = language.Format(req.Source) });
            api.MapPost("/preview", (PreviewRequest req) => Diagram.Project(req));
            api.MapPost("/run", async (RunRequest req, HttpContext http) =>
            {
                http.Response.ContentType = "application/x-ndjson";
                async Task Write(object item)
                {
                    if (http.RequestAborted.IsCancellationRequested) return;
                    await http.Response.WriteAsync(JsonSerializer.Serialize(item, JsonSerializerOptions.Web) + "\n");
                    await http.Response.Body.FlushAsync();
                }
                try
                {
                    var result = await workspace.Run(req, Write);
                    await Write(new { result });
                }
                catch (Exception e) when (http.Response.HasStarted && e is InvalidDataException or InvalidOperationException or ScriptError)
                {
                    await Write(new { error = e.Message });
                }
            });
            api.MapGet("/pending", workspace.Pending);
            api.MapPost("/resume", (EventReply reply) => workspace.Resume(reply));
            api.MapPost("/decide", (Decision req) => workspace.Decide(req));
        }
    }
    app.MapElsaStudio();
    await app.StartAsync();
    var url = $"{app.Urls.Single()}/elsascript";
    Console.WriteLine($"ElsaScript Studio {url}");
    if (openBrowser) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
    await app.WaitForShutdownAsync();
}

[StudioModule("elsascript", "ElsaScript", "navigation", "routes", "http")]
[ShellFeature(name: "ElsaScriptStudio", DisplayName = "ElsaScript")]
public sealed class ElsaScriptFeature : IShellFeature
{
    public void ConfigureServices(IServiceCollection services) { }
}
