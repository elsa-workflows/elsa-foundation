using System.Text.Json;
using System.Text.Json.Nodes;
using ElsaScript;
using ElsaScript.Hosting;

namespace Innovation.Studio;

internal sealed record PreviewRequest(string Name, string Source, string? Entry);
internal sealed record ToolRequest(string Source, int Position = 0);
internal static class ScriptDiagram
{
    public static object Project(PreviewRequest request, Catalog catalog, ScriptDirectory? host,
        Func<string, JsonObject> defaults, Action<Script, string>? validate = null,
        Func<string, string, string>? localId = null, Action<string>? validateHost = null)
    {
        if (!request.Name.EndsWith(".elsa", StringComparison.Ordinal)) throw new InvalidDataException("Choose an ElsaScript file.");
        var service = new LanguageService(catalog);
        var colors = service.Highlight(request.Source);
        try
        {
            validateHost?.Invoke(request.Source);
            return ProjectScript(request, catalog, colors, host, defaults, validate, localId);
        }
        catch (ScriptError e)
        {
            string? id = null;
            if (host != null)
            {
                try
                {
                    var entries = Script.Declarations(request.Source).Values.Where(w => w.Id != null).ToArray();
                    id = (entries.FirstOrDefault(w => w.Name == request.Entry) ?? entries.FirstOrDefault())?.Id;
                }
                catch (ScriptError) { /* An incomplete document may have no identity yet. */ }
            }
            return new { id, colors, problem = new { message = e.Message, range = LanguageService.Diagnostic(request.Source, e.At) } };
        }
    }

    private static object ProjectScript(PreviewRequest request, Catalog catalog, SpanInfo[] colors, ScriptDirectory? host,
        Func<string, JsonObject> defaults, Action<Script, string>? validate, Func<string, string, string>? localId)
    {
        var script = Script.Compile(request.Source, catalog);
        var entries = script.Workflows.Values.Where(w => host == null || w.Id != null).Select(w => w.Name).ToArray();
        if (entries.Length == 0 && localId != null) entries = script.Workflows.Keys.ToArray();
        if (entries.Length == 0) throw new ScriptError(script.Workflows.Values.First().At, "Add @id to publish this workflow.");
        var entry = request.Entry != null && entries.Contains(request.Entry) ? request.Entry : entries[0];
        var definition = script.Workflows[entry];
        validate?.Invoke(script, entry);
        var compiled = localId == null ? host?.Compile(request.Source, entry) :
            host?.CompileLocal(request.Source, entry, localId(request.Name, entry));
        var dependencies = compiled?.Executable.Dependencies.Select(d => host!.Contracts.Single(c => c.ArtifactId == d.ArtifactId))
            .ToArray();
        return new
        {
            entry, entries, id = compiled?.Id ?? definition.Id, name = definition.Name, parameters = definition.Parameters.Keys,
            signature = script.Signatures[entry], version = compiled?.Executable.Identity.ArtifactVersion ?? definition.Version, artifact = compiled?.ArtifactId, dependencies,
            inputs = defaults(compiled?.Id ?? entry), colors,
            activities = WorkflowTree.Activities(script, request.Source),
            diagrams = script.Workflows.Values.Select(d => new { d.Name, line = d.At.Line,
                tree = WorkflowTree.Visit(d.Body, request.Source, script) with { Label = d.Name, Line = d.At.Line, Column = d.At.Column } })
        };
    }
}
