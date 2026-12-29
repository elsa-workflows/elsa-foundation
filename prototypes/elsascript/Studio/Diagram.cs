using System.Text.Json;
using System.Text.Json.Nodes;
using ElsaScript;
using ElsaScript.Hosting;
using ElsaScript.Native;

namespace Innovation.Studio;

internal sealed record PreviewRequest(string Name, string Source, string? Entry);
internal sealed record ToolRequest(string Source, int Position = 0);
internal sealed record TimeoutEdit(int Start, string Literal);
internal sealed record Step(string Label, string Kind, Step[] Children, int? Line = null, TimeoutEdit? Timeout = null, int? From = null, int? To = null, int Column = 1);

internal static class Diagram
{
    public static object Project(PreviewRequest request, ScriptDirectory? host = null)
    {
        if (host != null && !request.Name.EndsWith(".elsa", StringComparison.Ordinal)) throw new InvalidDataException("Choose an ElsaScript file.");
        if (request.Name == Workspace.Example)
        {
            var state = new OrderDispatch().Compile();
            var root = JsonSerializer.SerializeToNode(state.RootActivity, JsonSerializerOptions.Web)!.AsObject();
            return new { diagram = Activity(root) };
        }
        if (request.Name.EndsWith(".json", StringComparison.Ordinal))
        {
            var docs = WorkflowSources.Envelopes(request.Source);
            var roots = docs.Select(doc => Activity(((doc["state"] ?? doc)["rootActivity"] ?? doc).AsObject())).ToArray();
            return new { diagram = roots.Length == 1 ? roots[0] : new Step("Definitions", "collection", roots) };
        }
        var catalog = host?.Language ?? Contracts.Create();
        var service = new LanguageService(catalog);
        var colors = service.Highlight(request.Source);
        try { return ProjectScript(request, catalog, colors, host); }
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

    private static object ProjectScript(PreviewRequest request, Catalog catalog, SpanInfo[] colors, ScriptDirectory? host)
    {
        var script = Script.Compile(request.Source, catalog);
        var entries = script.Workflows.Values.Where(w => host == null || w.Id != null).Select(w => w.Name).ToArray();
        if (entries.Length == 0) throw new ScriptError(script.Workflows.Values.First().At, "Add @id to publish this workflow.");
        var entry = request.Entry != null && entries.Contains(request.Entry) ? request.Entry : entries[0];
        var definition = script.Workflows[entry];
        if (host == null) _ = new Compiler(script, Contracts.Bind).Build(entry, "preview");
        var compiled = host?.Compile(request.Source, entry);
        var dependencies = compiled?.Executable.Dependencies.Select(d => host!.Contracts.Single(c => c.ArtifactId == d.ArtifactId))
            .ToArray();
        return new
        {
            entry, entries, id = definition.Id, name = definition.Name, parameters = definition.Parameters.Keys,
            signature = script.Signatures[entry], version = compiled?.Executable.Identity.ArtifactVersion ?? definition.Version, artifact = compiled?.ArtifactId, dependencies,
            inputs = host == null ? Contracts.Defaults(entry) : definition.Id == "invoice.delivery"
                ? new JsonObject { ["invoice"] = new JsonObject { ["id"] = "INV-1042" } }
                : definition.Id is "elsa.release" or "elsa.versioned-release" or "elsa.check-platforms" ? new JsonObject { ["version"] = "4.0.0-rc.1" } : new JsonObject(), colors,
            diagrams = script.Workflows.Values.Select(d => new { d.Name, line = d.At.Line,
                tree = Visit(d.Body, request.Source, script) with { Label = d.Name, Line = d.At.Line, Column = d.At.Column } })
        };
    }

    private static Step Visit(Syntax node, string source, Script script)
    {
        Step Child(Syntax x) => Visit(x, source, script);
        Step Branch(Syntax part, int i) => new(node.Keys[i], "branch", [Child(part)]);
        if (node.Kind is Kind.Bind or Kind.Unpack or Kind.Discard or Kind.Assign &&
            node.Parts[0].Kind is Kind.Call or Kind.Parallel or Kind.Map) return Child(node.Parts[0]);
        if (node.Kind == Kind.Construct)
        {
            var block = script.Bindings[node.Name].Block!;
            var children = node.Keys.Select((key, index) =>
            {
                var slot = block.Slots.Single(s => s.Name == key);
                var child = node.Parts[index + 1];
                return new Step(slot.Label, "branch", [Child(child)], child.At.Line, Column: child.At.Column);
            });
            return new(block.Label, "group", [.. node.Parts[0].Parts.SelectMany(Calls).Select(Child), .. children],
                node.At.Line, From: node.CallRange?.Start, To: node.CallRange?.End, Column: node.At.Column);
        }
        if (node.Kind == Kind.Parallel)
            return new("Parallel", "parallel", node.Parts.Select(Branch).ToArray(), node.At.Line, Column: node.At.Column);
        if (node.Kind == Kind.If)
        {
            var branches = new[] { new Step("Then", "branch", [Child(node.Parts[1])]),
                new Step("Else", "branch", node.Parts[2].Parts.Length == 0 ? [] : [Child(node.Parts[2])]) };
            return new("If " + Expression(node.Parts[0]), "decision", [.. Calls(node.Parts[0]).Select(Child), .. branches], node.At.Line, Column: node.At.Column);
        }
        if (node.Kind == Kind.Try)
            return new("Try", "group", [Child(node.Parts[0]), new("Catch", "branch", [Child(node.Parts[1])])], node.At.Line, Column: node.At.Column);
        if (node.Kind is Kind.For or Kind.Map or Kind.While or Kind.Do)
        {
            var limit = node.Limit == int.MaxValue ? "" : $" · limit {node.Limit}";
            var loop = node.Kind switch
            {
                Kind.Map => $"Parallel for {node.Name}{limit}", Kind.For => $"For {node.Name}",
                Kind.Do => "Do while " + Expression(node.Parts[0]), _ => "While " + Expression(node.Parts[0])
            };
            return new(loop, "loop", [Child(node.Parts[1])], node.At.Line, Column: node.At.Column);
        }
        if (node.Kind == Kind.Block)
            return new("", "block", node.Parts.Select(Child).ToArray(), node.At.Line, Column: node.At.Column);
        if (node.Kind == Kind.Call)
        {
            TimeoutEdit? edit = null;
            if (node.Name == "independentReview" && node.Parts is [_, { Kind: Kind.Record } options] &&
                Array.IndexOf(options.Keys, "reassignAfter") is int index && index >= 0 &&
                options.Parts[index] is { Kind: Kind.Literal, Name: "Duration", LiteralRange: { } range })
                edit = new(range.Start, source.Substring(range.Start, range.Length));
            return new(node.Name, "call", node.Parts.SelectMany(Calls).Select(Child).ToArray(), node.At.Line, edit,
                node.CallRange?.Start, node.CallRange?.End, node.At.Column);
        }
        var label = node.Kind switch
        {
            Kind.Bind => "Set " + node.Name, Kind.Assign => "Update " + node.Name,
            Kind.Return when node.Parts.Length > 0 => "Return " + Expression(node.Parts[0]),
            _ => node.Kind.ToString()
        };
        return new(label, "step", node.Parts.SelectMany(Calls).Select(Child).ToArray(), node.At.Line, Column: node.At.Column);
    }

    private static IEnumerable<Syntax> Calls(Syntax node) => node.Kind is Kind.Call or Kind.Parallel or Kind.Map
        ? [node] : node.Parts.SelectMany(Calls);

    private static string Expression(Syntax x) => x.Kind switch
    {
        Kind.Read => x.Name, Kind.Field => Expression(x.Parts[0]) + "." + x.Name,
        Kind.Unary => x.Name + Expression(x.Parts[0]),
        Kind.Binary => $"{Expression(x.Parts[0])} {x.Name} {Expression(x.Parts[1])}",
        Kind.Call => x.Name + "(…)", Kind.Literal => x.Value?.ToJsonString() ?? "null",
        Kind.Record => "{ " + string.Join(", ", x.Keys) + " }", _ => "…"
    };

    private static Step Activity(JsonObject node)
    {
        var activity = node["activityVersionId"]?.GetValue<string>() ?? throw new InvalidDataException("Expected an Elsa root activity with activityVersionId.");
        var structure = node["structure"];
        if (structure?["kind"]?.GetValue<string>() == "elsa.sequence.structure" &&
            structure["payload"]?["activities"] is JsonArray children)
            return new("Sequence", "block", children.Select(child => Activity(child?.AsObject() ??
                throw new InvalidDataException("A sequence child is missing."))).ToArray());
        var id = node["nodeId"]?.GetValue<string>();
        return new((id == null ? activity : $"{id} · {activity}") + (structure == null ? "" : " (opaque structure)"), "call", []);
    }
}
