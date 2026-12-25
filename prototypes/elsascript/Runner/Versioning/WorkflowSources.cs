using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Primitives.Versioning;
using ElsaScript;
using ElsaScript.Native;

namespace Innovation;

public sealed record WorkflowDependency(string Id, string Version, string ArtifactId, string ArtifactHash);
public sealed record Candidate(string Id, string? Requested, string File, string Entry, string Fingerprint,
    WorkflowDependency[]? Dependencies = null);

/// <summary>Read a single committed input. A helper participates only through the entries that call it.</summary>
public static class WorkflowSources
{
    public static string Digest(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    public static string Revision(string text) => Digest(Encoding.UTF8.GetBytes(text));

    public static Candidate[] Discover(IReadOnlyDictionary<string, string> files)
    {
        var entries = new SortedDictionary<string, Candidate>(StringComparer.Ordinal);
        var locks = ReadContracts(files);
        foreach (var (file, source) in files)
        {
            if (string.IsNullOrWhiteSpace(file) || file.Contains('/') || file.Contains('\\') || file.Any(char.IsControl))
                throw new InvalidDataException("Expected a flat workflow directory.");
            if (!file.EndsWith(".elsa", StringComparison.Ordinal) && !file.EndsWith(".json", StringComparison.Ordinal))
                throw new InvalidDataException($"Unsupported source file: {file}");
            if (file.EndsWith(".workflow.json", StringComparison.Ordinal)) continue;
            try
            {
                var candidates = file.EndsWith(".elsa", StringComparison.Ordinal)
                    ? FromScript(file, source, locks) : FromJson(file, source);
                foreach (var item in candidates)
                    if (!entries.TryAdd(item.Id, item))
                        throw new InvalidDataException($"Duplicate workflow ID '{item.Id}' in {entries[item.Id].File} and {file}.");
            }
            catch (Exception e) when (e is ScriptError or JsonException or InvalidOperationException)
            { throw new InvalidDataException($"{file}: {e.Message}", e); }
        }
        if (entries.Count == 0)
            throw new InvalidDataException("No registered workflows. Add @id to each ElsaScript entry point.");
        return [.. entries.Values];
    }

    public static WorkflowContract[] ReadContracts(IReadOnlyDictionary<string, string> files)
    {
        var contracts = new Dictionary<string, WorkflowContract>(StringComparer.Ordinal);
        foreach (var (file, source) in files.Where(x => x.Key.EndsWith(".workflow.json", StringComparison.Ordinal)))
        {
            var c = JsonSerializer.Deserialize<WorkflowContract>(source, ReleaseJson.Options);
            if (c == null || string.IsNullOrWhiteSpace(c.Id) || !SemVer.TryParse(c.Version, out _) ||
                string.IsNullOrWhiteSpace(c.ArtifactId) || string.IsNullOrWhiteSpace(c.ArtifactHash) ||
                c.Parameters.Length != c.Signature.Inputs.Length || c.Parameters.Distinct().Count() != c.Parameters.Length ||
                !contracts.TryAdd(c.Id, c))
                throw new InvalidDataException($"Invalid or duplicate workflow contract in {file}.");
        }
        return contracts.Values.ToArray();
    }

    private static IEnumerable<Candidate> FromScript(string file, string source, WorkflowContract[] locks)
    {
        var catalog = Contracts.Create();
        foreach (var contract in locks) catalog.Register(contract.Export());
        var script = Script.Compile(source, catalog);
        var registered = script.Workflows.Values.Where(w => w.Id != null).ToArray();
        if (registered.Length == 0)
            throw new InvalidDataException($"{file}: no @id. Give a released entry point a stable identifier.");
        foreach (var entry in registered)
        {
            var used = new Dictionary<string, WorkflowDependency>(StringComparer.Ordinal);
            var fingerprint = Fingerprint(script, entry, used);
            if (used.ContainsKey(entry.Id!)) throw new InvalidDataException("A published workflow cannot call itself.");
            if (used.Count == 0) _ = new Compiler(script, Contracts.Bind).Build(entry.Name, "validation");
            yield return new(entry.Id!, entry.Version, file, entry.Name, fingerprint,
                used.Count == 0 ? null : used.Values.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray());
        }
    }

    // Hash the checked structure, never line numbers, source positions or generated Native node IDs.
    // The catalog revision pins the bundled activity implementations. Include only reachable signatures.
    public static string Fingerprint(Script script, Definition entry, Dictionary<string, WorkflowDependency>? used = null)
    {
        using var buffer = new MemoryStream();
        using var json = new Utf8JsonWriter(buffer, new() { MaxDepth = 1024 });
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var calls = new Queue<string>();
        calls.Enqueue(entry.Name);
        json.WriteStartArray();
        json.WriteStringValue("elsascript/1+fixture-catalog/1");
        while (calls.TryDequeue(out var name))
        {
            if (!visited.Add(name)) continue;
            json.WriteStartArray();
            json.WriteStringValue(name);
            JsonSerializer.Serialize(json, script.Signatures[name], ReleaseJson.Options);
            if (script.Bindings.TryGetValue(name, out var item))
            {
                json.WriteStringValue(item.Activity == null ? item.Identity : $"{item.Activity}@{item.Version}");
                if (item.Workflow is { } target)
                {
                    if (used != null) used[target.Id] = new(target.Id, target.Version, target.ArtifactId, target.ArtifactHash);
                    JsonSerializer.Serialize(json, target, ReleaseJson.Options);
                }
                if (item.Contract != null && item.Identity != Contracts.LegacyExport)
                    json.WriteStringValue(item.Contract);
            }
            if (script.Workflows.TryGetValue(name, out var definition))
            {
                JsonSerializer.Serialize(json, definition.Parameters.Keys);
                WriteNode(definition.Body);
            }
            json.WriteEndArray();
        }
        json.WriteEndArray();
        json.Flush();
        return Digest(buffer.ToArray());

        void WriteNode(Syntax node)
        {
            if (node.Kind == Kind.Call && node.Name != "values") calls.Enqueue(node.Name);
            json.WriteStartArray();
            json.WriteStringValue(node.Kind.ToString());
            json.WriteStringValue(node.Name);
            json.WriteNumberValue(node.Limit);
            JsonSerializer.Serialize(json, node.Keys);
            JsonSerializer.Serialize(json, node.Value);
            JsonSerializer.Serialize(json, node.Annotation, ReleaseJson.Options);
            foreach (var child in node.Parts) WriteNode(child);
            json.WriteEndArray();
        }
    }

    public static JsonObject[] Envelopes(string text)
    {
        var root = JsonNode.Parse(text, documentOptions: new() { AllowDuplicateProperties = false });
        return root switch
        {
            JsonObject one => [one],
            JsonArray many when many.Count > 0 && many.All(x => x is JsonObject) => [.. many.Cast<JsonObject>()],
            _ => throw new InvalidDataException("Expected a workflow document or a nonempty array of workflow envelopes.")
        };
    }

    private static IEnumerable<Candidate> FromJson(string file, string source)
    {
        foreach (var item in Envelopes(source))
        {
            var id = item["definitionId"]?.GetValue<string>();
            var version = item["version"]?.GetValue<string>();
            var state = item["state"] as JsonObject ?? item;
            if (string.IsNullOrWhiteSpace(id) || state["rootActivity"] is not JsonObject ||
                version != null && !SemVer.TryParse(version, out _))
                throw new InvalidDataException($"{file}: expected definitionId, rootActivity and an optional semantic version.");
            var normalized = Normalize(state, state == item);
            yield return new(id, version, file, item["name"]?.GetValue<string>() ?? id, Revision(normalized!.ToJsonString()));
        }
    }

    private static JsonNode? Normalize(JsonNode? node, bool envelope = false) => node switch
    {
        JsonObject obj => new JsonObject(obj.Where(x => !envelope || x.Key is not ("version" or "definitionId" or "name" or "description"))
            .OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => KeyValuePair.Create(x.Key, Normalize(x.Value)))),
        JsonArray list => new JsonArray(list.Select(x => Normalize(x)).ToArray()),
        _ => node?.DeepClone()
    };
}
