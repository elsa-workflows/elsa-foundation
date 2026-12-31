using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.KernelHost;
using ElsaScript.Hosting;
using ElsaScript.Hosting.Sqlite;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ElsaScript.Remote;

/// <summary>One dedicated SQLite shell. Read access covers all its runs, inputs, source and history.
/// The application owns authentication, allowed root definitions and safe public feature settings.</summary>
public static class ConnectedEndpoints
{
    private sealed record Decision(string Task, bool? Approve);

    public static void MapElsaScript(this IEndpointRouteBuilder endpoints, IServiceScopeFactory factory,
        string journalPath, IReadOnlySet<string> allowedStarts, IReadOnlyDictionary<string,string> packages,
        IReadOnlyDictionary<string,JsonObject> features, AuthoringOptions? authoring = null)
    {
        if (authoring?.Drafts != null && ReferenceEquals(authoring.Drafts, factory))
            throw new ArgumentException("Drafts require a separate host.");
        var gate = new SemaphoreSlim(1, 1);
        var journal = new StartJournal(journalPath);
        var api = endpoints.MapGroup("/elsascript/v1").RequireAuthorization(p => p.RequireAuthenticatedUser()
            .RequireClaim(ClaimTypes.NameIdentifier).RequireClaim("elsascript", "read"));

        async Task<IResult> Execute(Func<IServiceProvider, Task<object>> action, CancellationToken token, bool write = false, IServiceScopeFactory? scope = null)
        {
            if (write) await gate.WaitAsync(token);
            try { return Results.Json(await LocalElsa.InScope(scope ?? factory, action)); }
            catch (ScriptError e) { return Results.BadRequest(new { error = e.Message, line = e.At.Line }); }
            catch (InvalidDataException e) { return Results.Conflict(new { error = e.Message }); }
            catch (MissingRun) { return Results.NotFound(); }
            catch (Conflict e) { return Results.Conflict(new { error = e.Message }); }
            catch (ArgumentException e) { return Results.BadRequest(new { error = e.Message }); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (InvalidOperationException) { return Results.Conflict(new { error = "Operation unavailable. Refresh the run or publication." }); }
            finally { if (write) gate.Release(); }
        }

        api.MapGet("/catalog", (ClaimsPrincipal user, CancellationToken token) => Execute(async services =>
        {
            var scripts = await Catalog(services, token);
            return new
            {
                protocol = 1, authoring = authoring != null, drafts = authoring?.Drafts != null,
                subject = user.FindFirstValue(ClaimTypes.NameIdentifier),
                permissions = user.FindAll("elsascript").Select(c => c.Value), packages, features,
                exports = scripts.Language.Exports.Where(e => e.Workflow == null).OrderBy(e => e.Identity)
                    .Select(e => new { e.Module, e.Name, e.Version, e.Signature, e.Help.Parameters, e.Activity,
                        kind = e.Block != null ? "block" : e.Function != null ? "function" : "activity", slots = e.Block?.Slots }),
                workflows = scripts.Contracts.Select(c => new { c.Id, c.Version, c.Name, c.Parameters, c.Signature, c.ArtifactId,
                    ownership = authoring?.Managed.Contains(c.Id) == true ? "server" : "application",
                    canStart = allowedStarts.Contains(c.Id) && user.HasClaim("elsascript", "start") })
            };
        }, token));

        api.MapPost("/check", (SourceRequest request, CancellationToken token) => Execute(async services =>
        {
            var entry = Authoring.Entry(request, packages, features);
            var scripts = await Catalog(services, token);
            var workflow = scripts.CompileLocal(request.Source, entry, "remote.check");
            return new { valid = true, entry, workflow.Id, inputs = workflow.Parameters.Keys,
                dependencies = workflow.Executable.Dependencies.Select(d => d.ArtifactId) };
        }, token)).RequireAuthorization(p => p.RequireClaim("elsascript", "check"));

        api.MapPost("/starts", (StartRequest request, ClaimsPrincipal user, CancellationToken token) =>
            !allowedStarts.Contains(request.Definition) ? Task.FromResult(Results.Forbid()) :
            Execute(async services => await journal.StartAsync(services, await Catalog(services, token),
                user.FindFirstValue(ClaimTypes.NameIdentifier)!, request, token), token, true))
            .RequireAuthorization(p => p.RequireClaim("elsascript", "start"));

        MapRuns(api, factory);
        if (authoring != null)
        {
            var service = new Authoring(authoring, packages, features);
            api.MapGet("/source", (string definition, CancellationToken token) => Execute(async services =>
            {
                var scripts = await Catalog(services, token);
                var published = (await scripts.PublicationsAsync(token)).SingleOrDefault(p => p.Contract.Id == definition);
                if (published?.Source == null) throw new ArgumentException("No visible ElsaScript source for this publication.");
                return new { published.Source, published.Contract, published.Dependencies };
            }, token)).RequireAuthorization(p => p.RequireClaim("elsascript", "author", "publish"));

            api.MapPost("/proposals", (SourceRequest request, ClaimsPrincipal user, CancellationToken token) =>
                Execute(async services => await service.PreviewAsync(await Catalog(services, token), request,
                    user.FindFirstValue(ClaimTypes.NameIdentifier)!, token), token, true))
                .RequireAuthorization(p => p.RequireClaim("elsascript", "author"));
            api.MapGet("/proposals/{id}", (string id, CancellationToken token) =>
                Execute(_ => Task.FromResult(service.Review(id)), token))
                .RequireAuthorization(p => p.RequireClaim("elsascript", "author", "publish"));
            api.MapPost("/proposals/{id}/publish", (string id, PublishRequest request, ClaimsPrincipal user, CancellationToken token) =>
                Execute(async services => await service.PublishAsync(await Catalog(services, token), id,
                    request.Source, user.FindFirstValue(ClaimTypes.NameIdentifier)!, token), token, true))
                .RequireAuthorization(p => p.RequireClaim("elsascript", "publish"));
            api.MapGet("/audit", (CancellationToken token) =>
                Execute(async services => service.Audit(await Catalog(services, token)), token, true))
                .RequireAuthorization(p => p.RequireClaim("elsascript", "author", "publish"));
            api.MapPost("/proposals/{id}/draft", (string id, DraftRequest request, CancellationToken token) =>
                Execute(async services => await service.DraftAsync(await Catalog(services, token), id,
                    request.Inputs ?? throw new ArgumentException("Supply draft inputs."), token), token, true))
                .RequireAuthorization(p => p.RequireClaim("elsascript", "draft"));
            if (authoring.Drafts != null)
                MapRuns(api.MapGroup("/drafts").RequireAuthorization(p => p.RequireClaim("elsascript", "draft-read")), authoring.Drafts);
        }

        void MapRuns(RouteGroupBuilder group, IServiceScopeFactory host)
        {
            group.MapGet("/runs/{id}", (string id, CancellationToken token) => Execute(async services =>
                await LocalElsa.ObserveAsync(services, await Resolve(services, id, token), "show", token), token, scope: host));

            group.MapPost("/runs/{id}/decision", (string id, Decision request, ClaimsPrincipal user, CancellationToken token) =>
                Execute(async services =>
                {
                    if (request.Approve is not { } approve || string.IsNullOrWhiteSpace(request.Task))
                        throw new ArgumentException("Supply an open task ID and an explicit decision.");
                    var run = await Resolve(services, id, token);
                    var view = await LocalElsa.ObserveAsync(services, run, "show", token);
                    var task = view.GetProperty("tasks").EnumerateArray().Where(t => t.GetProperty("id").GetString() == request.Task).ToArray();
                    if (task.Length != 1) throw new Conflict("Task is not open for this run.");
                    if (task[0].GetProperty("assigneeId").GetString() != user.FindFirstValue(ClaimTypes.NameIdentifier))
                        throw new UnauthorizedAccessException();
                    await LocalElsa.DecideAsync(services, run, request.Task, approve, token);
                    return new { run, answered = request.Task };
                }, token, true, host)).RequireAuthorization(p => p.RequireClaim("elsascript", "decide"));

            group.MapPost("/runs/{id}/cancel", (string id, CancellationToken token) => Execute(async services =>
            {
                var run = await Resolve(services, id, token);
                await LocalElsa.CancelAsync(services, run, token);
                return new { run };
            }, token, true, host)).RequireAuthorization(p => p.RequireClaim("elsascript", "cancel"));
        }
    }

    private static async Task<ScriptDirectory> Catalog(IServiceProvider services, CancellationToken token)
    {
        var scripts = services.GetRequiredService<ScriptDirectory>();
        await scripts.LoadWorkflowsAsync(token);
        return scripts;
    }

    private sealed class MissingRun : Exception;

    private static async Task<string> Resolve(IServiceProvider services, string prefix, CancellationToken token)
    {
        if (prefix.Length is < 8 or > 64 || !prefix.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Use at least eight hexadecimal characters.");
        var runs = services.GetRequiredService<KernelRuns>();
        if (prefix.Length == 64)
        {
            var id = prefix.ToUpperInvariant();
            return (await runs.GetAsync(new(id), token)).Run == null ? throw new MissingRun() : id;
        }
        string? found = null;
        await foreach (var (view, _) in runs.ListAsync(null, token))
        {
            if (!view.Header.Ref.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (found != null) throw new Conflict("Ambiguous run ID. Use a longer prefix.");
            found = view.Header.Ref.Id;
        }
        return found ?? throw new MissingRun();
    }
}
