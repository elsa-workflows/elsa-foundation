using Elsa.Studio.Hosting;
using Elsa.Studio.Hosting.Themes;
using ElsaScript;
using System.Text.Json;

namespace Innovation.Studio;

internal static class Loopback
{
    internal static WebApplication Create(string shellsFile = "shells.json")
    {
        var app = StudioShell.Create(shellsFile, studio => studio.AddElsaStudioThemes());
        app.Use(async (http, next) =>
        {
            var req = http.Request;
            try { await next(); }
            catch (Exception e) when (req.Path.StartsWithSegments("/innovation") && !http.Response.HasStarted &&
                e is ArgumentException or IOException or InvalidOperationException or JsonException or UnauthorizedAccessException or InvalidDataException or ScriptError)
            {
                http.Response.StatusCode = e switch { RevisionConflict => 409, PreviewChanged => 412, _ => 400 };
                await http.Response.WriteAsJsonAsync(new { error = e.Message, line = (e as ScriptError)?.At.Line });
            }
        });
        app.UseElsaStudio();
        return app;
    }

    internal static Task ServeAsync(WebApplication app, bool openBrowser, CancellationToken token = default, Action<string>? listening = null) =>
        StudioShell.ServeAsync(app, openBrowser, token, listening);
}
