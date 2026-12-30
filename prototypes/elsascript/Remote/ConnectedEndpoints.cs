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
    private sealed record CheckRequest(string Source, string? Entry);
    private sealed record Decision(string Task, bool? Approve);

    public static void MapElsaScript(this IEndpointRouteBuilder endpoints, IServiceScopeFactory factory,
        string journalPath, IReadOnlySet<string> allowedStarts, IReadOnlyDictionary<string,string> packages,
        IReadOnlyDictionary<string,JsonObject> features)
    {
        var gate = new SemaphoreSlim(1, 1);
        var journal = new StartJournal(journalPath);
        var api = endpoints.MapGroup("/elsascript/v1").RequireAuthorization(p => p.RequireAuthenticatedUser()
            .RequireClaim(ClaimTypes.NameIdentifier).RequireClaim("elsascript", "read"));

        async Task<IResult> Execute(Func<IServiceProvider, Task<object>> action, CancellationToken token, bool write = false)
        {
            if (write) await gate.WaitAsync(token);
            try { return Results.Json(await LocalElsa.InScope(factory, action)); }
            catch (ScriptError e) { return Results.BadRequest(new { error = e.Message, line = e.At.Line }); }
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
                protocol = 1, subject = user.FindFirstValue(ClaimTypes.NameIdentifier),
                permissions = user.FindAll("elsascript").Select(c => c.Value), packages, features,
                exports = scripts.Language.Exports.Where(e => e.Workflow == null).OrderBy(e => e.Identity)
                    .Select(e => new { e.Module, e.Name, e.Version, e.Signature, e.Help.Parameters, e.Activity,
                        kind = e.Block != null ? "block" : e.Function != null ? "function" : "activity", slots = e.Block?.Slots }),
                workflows = scripts.Contracts.Select(c => new { c.Id, c.Version, c.Name, c.Parameters, c.Signature, c.ArtifactId,
                    canStart = allowedStarts.Contains(c.Id) && user.HasClaim("elsascript", "start") })
            };
        }, token));

        api.MapPost("/check", (CheckRequest request, CancellationToken token) => Execute(async services =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(request.Source);
            var header = ScriptRequirements.Read(request.Source);
            foreach (var (name, version) in header.Packages)
                if (!packages.TryGetValue(name, out var installed) || installed != version)
                    throw new ScriptError(header.Locations["package:" + name], $"Target does not provide {name} {version}.");
            foreach (var (name, settings) in header.Features)
                if (!features.TryGetValue(name, out var configured) || settings.Any(pair =>
                    !configured.TryGetPropertyValue(pair.Key, out var value) || !JsonNode.DeepEquals(value, pair.Value)))
                    throw new ScriptError(header.Locations["feature:" + name], $"Target does not provide the requested feature settings for {name}.");
            var scripts = await Catalog(services, token);
            var declarations = Script.Declarations(request.Source).Values.ToArray();
            var candidates = declarations.Where(d => d.Id != null).ToArray();
            if (candidates.Length == 0) candidates = declarations;
            var entry = request.Entry ?? (candidates.Length == 1 ? candidates[0].Name :
                throw new ArgumentException("Choose a workflow with --entry NAME."));
            var workflow = scripts.CompileLocal(request.Source, entry, "remote.check");
            return new { valid = true, entry, workflow.Id, inputs = workflow.Parameters.Keys,
                dependencies = workflow.Executable.Dependencies.Select(d => d.ArtifactId) };
        }, token)).RequireAuthorization(p => p.RequireClaim("elsascript", "check"));

        api.MapPost("/starts", (StartRequest request, ClaimsPrincipal user, CancellationToken token) =>
            !allowedStarts.Contains(request.Definition) ? Task.FromResult(Results.Forbid()) :
            Execute(async services => await journal.StartAsync(services, await Catalog(services, token),
                user.FindFirstValue(ClaimTypes.NameIdentifier)!, request, token), token, true))
            .RequireAuthorization(p => p.RequireClaim("elsascript", "start"));

        api.MapGet("/runs/{id}", (string id, CancellationToken token) => Execute(async services =>
            await LocalElsa.ObserveAsync(services, await Resolve(services, id, token), "show", token), token));

        api.MapPost("/runs/{id}/decision", (string id, Decision request, ClaimsPrincipal user, CancellationToken token) =>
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
            }, token, true)).RequireAuthorization(p => p.RequireClaim("elsascript", "decide"));

        api.MapPost("/runs/{id}/cancel", (string id, CancellationToken token) => Execute(async services =>
        {
            var run = await Resolve(services, id, token);
            await LocalElsa.CancelAsync(services, run, token);
            return new { run };
        }, token, true)).RequireAuthorization(p => p.RequireClaim("elsascript", "cancel"));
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
