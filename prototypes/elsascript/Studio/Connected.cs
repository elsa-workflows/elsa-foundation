using ElsaScript.Hosting.Sqlite;
using System.Text.Json;
using Elsa.Workflows.Runtime.KernelHost;
using ElsaScript;
using ElsaScript.Hosting;
using System.Text.Json.Nodes;

namespace Innovation.Studio;

internal sealed record StartPublished(string Id, string Artifact, System.Text.Json.Nodes.JsonObject Inputs);
internal sealed record DraftRun(string Source, string Entry, string Artifact, JsonObject Inputs, string? Name = null);
internal sealed record CancelRun(string Run);
internal sealed record TaskDecision(string Run, string Task, bool Approve);

internal sealed class PreviewChanged() : InvalidOperationException("The selected workflow or a dependency changed. Refresh the preview to review its version.");

internal static class Connected
{
    public static void MapConnected(this RouteGroupBuilder api, IServiceScopeFactory factory, IServiceScopeFactory drafts, ScriptFiles workspace, Func<string, JsonObject> defaults,
        Func<string, string, string>? localId = null, Action<string>? validateHost = null)
    {
        Task<T> Author<T>(CancellationToken token, Func<ScriptDirectory, Task<T>> action) =>
            LocalElsa.InScope(factory, async services =>
            {
                var scripts = services.GetRequiredService<ScriptDirectory>();
                await scripts.LoadWorkflowsAsync(token);
                return await action(scripts);
            });

        api.MapGet("/publications", (CancellationToken token) => Author(token, scripts => scripts.PublicationsAsync(token)));
        api.MapPost("/launch", (StartPublished req, CancellationToken token) => Author(token, async scripts =>
        {
            if (!scripts.Contracts.Any(x => x.Id == req.Id && x.ArtifactId == req.Artifact)) throw new PreviewChanged();
            var run = await scripts.StartPublishedAsync(req.Id, req.Inputs, token);
            return new { run };
        }));

        api.MapPost("/draft", (DraftRun req, CancellationToken token) => Author(token, async scripts =>
        {
            var script = CheckPreview(scripts, req.Source, req.Entry, req.Artifact, req.Name);
            var bundle = await scripts.ExportDraftAsync(script, token);
            return await LocalElsa.InScope(drafts, async services =>
            {
                var isolated = services.GetRequiredService<ScriptDirectory>();
                await isolated.LoadWorkflowsAsync(token);
                var run = await isolated.StartDraftAsync(bundle, req.Inputs, token);
                return new { run };
            });
        }));

        api.MapPost("/language", (ToolRequest req, CancellationToken token) => Author(token, scripts =>
            Task.FromResult(new LanguageService(scripts.Language).Query(req.Source, req.Position))));
        api.MapPost("/format", (ToolRequest req, CancellationToken token) => Author(token, scripts =>
            Task.FromResult(new { source = new LanguageService(scripts.Language).Format(req.Source) })));
        api.MapPost("/preview", (PreviewRequest req, CancellationToken token) => Author(token, scripts =>
            Task.FromResult(workspace.IsJson(req.Name) ? JsonDiagram.Project(req.Source) :
                ScriptDiagram.Project(req, scripts.Language, scripts, defaults, localId: localId, validateHost: validateHost))));

        PublishedScript CheckPreview(ScriptDirectory scripts, string source, string entry, string? artifact, string? name)
        {
            validateHost?.Invoke(source);
            PublishedScript script;
            try
            {
                script = localId == null || name == null ? scripts.Compile(source, entry) :
                    scripts.CompileLocal(source, entry, localId(name, entry));
            }
            catch (ScriptError) when (artifact != null) { throw new PreviewChanged(); }
            if (script.ArtifactId != artifact) throw new PreviewChanged();
            return script;
        }

        PublishedScript Checked(ScriptDirectory scripts, RunRequest req)
        {
            if (!req.Name.EndsWith(".elsa", StringComparison.Ordinal)) throw new InvalidDataException("Choose an ElsaScript file.");
            var file = workspace.Read(req.Name);
            if (file.Revision != req.Revision) throw new RevisionConflict();
            var script = CheckPreview(scripts, file.Source, req.Entry, req.Artifact, req.Name);
            if (req.Published != scripts.Contracts.SingleOrDefault(x => x.Id == script.Id)?.ArtifactId)
                throw new PreviewChanged();
            return script;
        }

        api.MapPost("/publish", (RunRequest req, CancellationToken token) => Author(token, async scripts =>
        {
            var script = Checked(scripts, req);
            await scripts.PublishAsync(script, token);
            return new { script.Id, script.ArtifactId, version = script.Executable.Identity.ArtifactVersion };
        }));

        api.MapPost("/publish-run", (RunRequest req, CancellationToken token) => Author(token, async scripts =>
        {
            var script = Checked(scripts, req);
            var run = await scripts.PublishAndStartAsync(script, req.Inputs ?? new(), token);
            return new { run };
        }));

        MapRuns(api, factory);
        MapRuns(api.MapGroup("/drafts"), drafts);
    }

    private static void MapRuns(RouteGroupBuilder api, IServiceScopeFactory factory)
    {
        api.MapPost("/cancel", (CancelRun req, CancellationToken token) => LocalElsa.InScope(factory, async services =>
        {
            await LocalElsa.CancelAsync(services, req.Run, token);
            return new { accepted = true };
        }));

        api.MapPost("/task", (TaskDecision req, CancellationToken token) => LocalElsa.InScope(factory, async services =>
        {
            await LocalElsa.DecideAsync(services, req.Run, req.Task, req.Approve, token);
            return new { accepted = true };
        }));

        api.MapGet("/history", (CancellationToken token) => LocalElsa.InScope(factory, async services =>
        {
            var language = new LanguageService(new Catalog());
            var reports = new List<JsonElement>();
            await foreach (var (view, _) in services.GetRequiredService<KernelRuns>().ListAsync(null, token))
                reports.Add(await LocalElsa.ObserveAsync(services, view.Header.Ref.Id, "show", token));
            return reports.OrderByDescending(r => r.GetProperty("startedAt").GetDateTimeOffset())
                .Select(report => new { report, colors = language.Highlight(report.GetProperty("source").GetString()!) }).ToArray();
        }));
    }
}
