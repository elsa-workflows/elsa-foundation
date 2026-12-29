using System.Text.Json;
using System.Text.Json.Nodes;
using ElsaScript;
using ElsaScript.Hosting;
using ElsaScript.Native;

namespace Innovation.Studio;

internal static class Diagram
{
    public static object Project(PreviewRequest request)
    {
        if (request.Name == Workspace.Example)
        {
            var state = new OrderDispatch().Compile();
            var root = JsonSerializer.SerializeToNode(state.RootActivity, JsonSerializerOptions.Web)!.AsObject();
            return new { diagram = JsonDiagram.Activity(root) };
        }
        if (request.Name.EndsWith(".json", StringComparison.Ordinal)) return JsonDiagram.Project(request.Source);
        return ScriptDiagram.Project(request, Contracts.Create(), null, Contracts.Defaults,
            (script, entry) => new Compiler(script, Contracts.Bind).Build(entry, "preview"));
    }

    internal static JsonObject DemoInputs(string id) => id == "invoice.delivery"
                ? new JsonObject { ["invoice"] = new JsonObject { ["id"] = "INV-1042" } }
                : id is "elsa.release" or "elsa.versioned-release" or "elsa.check-platforms" ? new JsonObject { ["version"] = "4.0.0-rc.1" } : new JsonObject();
}
