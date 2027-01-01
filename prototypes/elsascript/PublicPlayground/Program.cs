using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;
using ElsaScript;
using ElsaScript.Testing;
using Innovation.Studio;

[assembly: SupportedOSPlatform("browser")]

public static partial class Playground
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Catalog Catalog = Simulation.Library();
    private static readonly LanguageService Language = new(Catalog);

    public static void Main() { }

    [JSImport("interact", "bridge")]
    internal static partial Task<string> Interact(string message);

    private static string Describe(Shape shape) => shape.Fields == null ? shape.ToString() :
        "{ " + string.Join(", ", shape.Fields.Select(f => $"{f.Key}: {Describe(f.Value)}")) + " }";

    // Describe both registered and script-defined activities from their checked signatures.
    private static object Port(Shape shape) => new
    {
        type = Describe(shape),
        fields = shape.Fields?.ToDictionary(p => p.Key, p => Describe(p.Value))
    };

    private static object Ports(Signature signature, IEnumerable<string> names) => new
    {
        parameters = names.Zip(signature.Inputs, (name, shape) => new { name, shape = Port(shape) }),
        result = Port(signature.Result)
    };

    private static string Encode(object value) => JsonSerializer.Serialize(value, Json);
    private static Script Compile(string source)
    {
        if (!ScriptRequirements.Read(source).IsEmpty)
            throw new InvalidDataException("This playground only runs built-in examples and imports. Remove package and feature declarations.");
        return Script.Compile(source, Catalog);
    }

    [JSExport]
    public static async Task<string> Request(string kind, string source, string data)
    {
        try
        {
            if (kind == "runBpmn") return Encode(await BpmnSimulation.RunAsync(source, data));
            if (source.Length > 12000 || data.Length > 4096) throw new InvalidDataException("Shorten the script or inputs.");
            if (kind == "library") return Encode(Catalog.Exports.Select(item => new {
                item.Module, item.Name, item.Help.Documentation, simulated = item.Activity != null,
                ports = Ports(item.Signature, item.Help.Parameters),
                signature = $"{item.Name}({string.Join(", ", item.Signature.Inputs.Select(Describe))}) → {Describe(item.Signature.Result)}"
            }));
            if (kind == "query") return Encode(Language.Query(source, int.Parse(data)));
            if (kind == "format") return Encode(new { source = Language.Format(source) });
            var script = Compile(source);
            var entry = kind == "runVisual"
                ? script.Workflows["PlaygroundVisual"]
                : script.Workflows.Values.FirstOrDefault(e => e.Id != null) ?? script.Workflows.Values.First();
            if (kind == "check") return Encode(new {
                entry = entry.Name, inputs = entry.Parameters.ToDictionary(p => p.Key, p => p.Value.ToString()),
                exports = script.Definitions.Values.Where(d => d.IsExported)
                    .Select(d => new { d.Name, line = d.At.Line, ports = Ports(script.Signatures[d.Name], d.Parameters.Keys) }),
                colors = Language.Highlight(source), activities = WorkflowTree.Activities(script, source),
                tree = WorkflowTree.Visit(entry.Body, source, script)
            });
            var inputs = JsonNode.Parse(data, documentOptions: new() { AllowDuplicateProperties = false }) as JsonObject
                ?? throw new InvalidDataException("Expected a JSON object for workflow inputs.");
            var simulation = new Simulation(Interact);
            Task<Response> Respond(Invocation call) => simulation.Respond(script.Bindings[call.Name].Activity!, call);
            var tests = new WorkflowTests(script, entry.Name);
            var result = await tests.SimulateAsync(inputs, Respond, (from, to) => Interact(Encode(new { kind = "timer", from, to })));
            return Encode(result);
        }
        catch (ScriptError e)
        {
            return Encode(new { error = e.Message, range = LanguageService.Diagnostic(source, e.At), colors = Language.Highlight(source) });
        }
        catch (Exception e) { return Encode(new { error = e.Message }); }
    }
}
