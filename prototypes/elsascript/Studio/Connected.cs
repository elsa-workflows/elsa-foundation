using System.Text.Json;
using Elsa.Workflows.Runtime.KernelHost;
using ElsaScript;
using ElsaScript.Hosting;
using ElsaScript.Invoices;

namespace Innovation.Studio;

internal sealed record CancelRun(string Run);
internal sealed record TaskDecision(string Run, string Task, bool Approve);

internal static class Connected
{
    public static void MapConnected(this RouteGroupBuilder api, IServiceScopeFactory factory, Workspace workspace, LanguageService language)
    {
        api.MapPost("/preview", (PreviewRequest req) => DemoHost.InScope(factory, services =>
            Task.FromResult(Diagram.Project(req, services.GetRequiredService<ScriptDirectory>()))));

        api.MapPost("/publish-run", (RunRequest req, CancellationToken token) => DemoHost.InScope(factory, async services =>
        {
            var file = workspace.Read(req.Name);
            if (file.Revision != req.Revision) throw new RevisionConflict();
            var scripts = services.GetRequiredService<ScriptDirectory>();
            var script = scripts.Compile(file.Source, req.Entry);
            var run = await scripts.PublishAndStartAsync(script, req.Inputs ?? new(), token);
            return new { run };
        }));

        api.MapPost("/cancel", (CancelRun req, CancellationToken token) => DemoHost.InScope(factory, async services =>
        {
            await DemoHost.CancelAsync(services, req.Run, token);
            return new { accepted = true };
        }));

        api.MapPost("/task", (TaskDecision req, CancellationToken token) => DemoHost.InScope(factory, async services =>
        {
            await DemoHost.DecideAsync(services, req.Run, req.Task, req.Approve, token);
            return new { accepted = true };
        }));

        api.MapGet("/history", (CancellationToken token) => DemoHost.InScope(factory, async services =>
        {
            var reports = new List<JsonElement>();
            await foreach (var (view, _) in services.GetRequiredService<KernelRuns>().ListAsync(null, token))
                reports.Add(await DemoHost.ObserveAsync(services, view.Header.Ref.Id, "show", token));
            return reports.OrderByDescending(r => r.GetProperty("startedAt").GetDateTimeOffset())
                .Select(report => new { report, colors = language.Highlight(report.GetProperty("source").GetString()!) }).ToArray();
        }));
    }
}
