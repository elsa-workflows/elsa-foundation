using System.Text.Json.Nodes;
using ElsaScript.Hosting;
using ElsaScript.Hosting.Sqlite;
using Innovation.Studio;

namespace ElsaScript.Studio;

/// <summary>Optional local developer UI for an application's SQLite shell. Only use with trusted local inputs.</summary>
public static class ScriptStudio
{
    public static async Task RunAsync(IServiceScopeFactory live, IServiceScopeFactory drafts,
        Func<string, JsonObject>? inputs = null, bool writable = false, bool openBrowser = false,
        IReadOnlyCollection<string>? jsonFiles = null, CancellationToken token = default, Action<string>? listening = null,
        Func<string, string, string>? localId = null, string? singleFile = null, Action<string>? validateHost = null)
    {
        if (ReferenceEquals(live, drafts)) throw new ArgumentException("Supply an independent draft store.");
        var mount = await LocalElsa.InScope(live, services => Task.FromResult(services.GetRequiredService<ScriptMount>()));
        var files = new ScriptFiles(mount.Directory, writable, jsonFiles: jsonFiles, singleFile: singleFile);
        await using var app = Loopback.Create("ElsaScript.Studio.Local/shells.json");
        var api = app.MapGroup("/innovation");
        api.MapGet("/files", files.ListScripts);
        api.MapGet("/file", (string name) => files.Read(name));
        api.MapPost("/save", (SaveRequest req) => files.Save(req));
        api.MapGet("/template", () => new { source = "@id(\"example.hello\")\nworkflow Hello(): String { return \"Hello\" }\n" });
        api.MapConnected(live, drafts, files, inputs ?? (_ => new()), localId, validateHost);
        await Loopback.ServeAsync(app, openBrowser, token, listening);
    }
}
