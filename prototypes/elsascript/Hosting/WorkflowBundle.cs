using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Elsa.Workflows.Runtime.Core.Models;

namespace ElsaScript.Hosting;

// Roots become live publications. Included dependencies are retained material, never "latest" candidates.
public sealed record WorkflowBundle(string Format, string[] Roots, WorkflowExecutable[] Artifacts)
{
    internal const string Current = "elsascript.bundle/1";
    private static readonly JsonSerializerOptions Options = Serialization();

    private static JsonSerializerOptions Serialization()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(type =>
        {
            if (type.Type != typeof(WorkflowExecutable)) return;
            foreach (var p in type.Properties.Where(p => p.Name is "nodes" or "nodesById").ToArray())
                type.Properties.Remove(p); // Derived indexes rebuilt by the constructor.
        });
        return new(JsonSerializerDefaults.Web) { TypeInfoResolver = resolver, MaxDepth = 256 };
    }

    public byte[] Encode() => JsonSerializer.SerializeToUtf8Bytes(this, Options);
    public static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    // Keep the 0.8 executable identity scheme. Packaging changes transport, not executable semantics.
    public static string ContentId(string id, string version, ExecutableNode root, WorkflowApi api) =>
        Digest(root.ActivityType == "ElsaScript.Program"
            ? JsonSerializer.SerializeToUtf8Bytes(new { compiler = "0.8", version, root }, JsonSerializerOptions.Web)
            : JsonSerializer.SerializeToUtf8Bytes(new { id, version, root, api }, JsonSerializerOptions.Web));

    public static WorkflowBundle Decode(byte[] bytes, string expectedDigest)
    {
        if (Digest(bytes) != expectedDigest) throw new InvalidDataException("Bundle digest mismatch.");
        var bundle = JsonSerializer.Deserialize<WorkflowBundle>(bytes, Options)
            ?? throw new InvalidDataException("Empty bundle.");
        if (bundle.Format != Current || !bytes.AsSpan().SequenceEqual(bundle.Encode()))
            throw new InvalidDataException("Unknown or noncanonical workflow bundle.");
        return bundle;
    }
}

public sealed partial class ScriptDirectory
{
    private static WorkflowApi Api(WorkflowExecutable item) =>
        JsonSerializer.Deserialize<WorkflowApi>(item.CompatibilityMetadata[WorkflowApi.Key])
        ?? throw new InvalidDataException("Missing published workflow contract.");

    private async Task<WorkflowExecutable> ReadAsync(string artifact, CancellationToken token)
    {
        var item = await store.FindAsync(artifact, token);
        if (item == null || item.Identity.ArtifactId != artifact || exposure?.Allows(item.Identity.DefinitionId) != true)
            throw new InvalidDataException("Missing or unavailable workflow dependency.");
        return item;
    }

    public async Task<WorkflowBundle> ExportAsync(IEnumerable<string> ids, CancellationToken token = default)
    {
        var roots = new List<WorkflowExecutable>();
        foreach (var id in ids.Order(StringComparer.Ordinal))
        {
            if (!referencesById.TryGetValue(id, out var reference))
                throw new InvalidOperationException($"No visible publication of {id}.");
            roots.Add(await ReadAsync(reference.Executable.ArtifactId, token));
        }
        return await CollectAsync(roots, token);
    }

    public Task<WorkflowBundle> ExportDraftAsync(PublishedScript draft, CancellationToken token = default) =>
        CollectAsync([draft.Executable], token);

    private async Task<WorkflowBundle> CollectAsync(List<WorkflowExecutable> roots, CancellationToken token)
    {
        var all = new Dictionary<string, WorkflowExecutable>(StringComparer.Ordinal);
        async Task Visit(WorkflowExecutable item, int depth = 0)
        {
            if (depth >= 128) throw new InvalidDataException("Workflow reference depth exceeded.");
            if (!all.TryAdd(item.Identity.ArtifactId, item)) return;
            foreach (var child in item.Dependencies)
                if (!all.ContainsKey(child.ArtifactId)) await Visit(await ReadAsync(child.ArtifactId, token), depth + 1);
        }
        foreach (var root in roots) await Visit(root);
        var bundle = new WorkflowBundle(WorkflowBundle.Current, roots.Select(x => x.Identity.ArtifactId).ToArray(),
            all.Values.OrderBy(x => x.Identity.ArtifactId, StringComparer.Ordinal).ToArray());
        ValidateBundle(bundle);
        return bundle;
    }

    // Validate the entire graph and the target host's activity contracts before the first write.
    private WorkflowExecutable[] ValidateBundle(WorkflowBundle bundle)
    {
        if (bundle.Format != WorkflowBundle.Current || bundle.Roots.Length == 0)
            throw new InvalidDataException("Missing bundle roots or unknown format.");
        var index = bundle.Artifacts.ToDictionary(item => item.Identity.ArtifactId, StringComparer.Ordinal);
        var visiting = new HashSet<string>();
        var ordered = new Dictionary<string, WorkflowExecutable>();
        WorkflowExecutable Visit(string key)
        {
            if (ordered.TryGetValue(key, out var found)) return found;
            if (!index.TryGetValue(key, out var item)) throw new InvalidDataException("Missing bundled dependency " + key);
            if (visiting.Count >= 128) throw new InvalidDataException("Workflow reference depth exceeded.");
            if (!visiting.Add(key)) throw new InvalidDataException("Cyclic workflow dependency.");
            var id = item.Identity;
            if (exposure?.Allows(id.DefinitionId) != true || id.ArtifactHash != "sha256:" + key ||
                item.InputContract?.Version != WorkflowExecutableInputContract.CurrentVersion)
                throw new InvalidDataException("Denied or incompatible workflow " + id.DefinitionId);
            var api = Api(item);
            new Catalog().Register(Describe(item).Export());
            if (WorkflowBundle.ContentId(id.DefinitionId, id.ArtifactVersion, item.RootActivity, api) != key)
                throw new InvalidDataException("Artifact content mismatch for " + id.DefinitionId);
            var calls = item.Nodes.Where(n => n.ActivityType == "ElsaScript.Call").ToDictionary(n => n.ExecutableNodeId);
            foreach (var edge in item.Dependencies)
            {
                var child = Visit(edge.ArtifactId);
                if (edge.ArtifactHash != child.Identity.ArtifactHash)
                    throw new InvalidDataException("Dependency hash mismatch.");
                foreach (var node in edge.DispatchNodeIds)
                {
                    if (!calls.Remove(node, out var call) ||
                        !call.Metadata.TryGetValue(WorkflowReferencePin.MetadataPrefix + "Target", out var raw) ||
                        JsonSerializer.Deserialize<WorkflowReferencePin>(raw, Json)?.Executable != child.Identity)
                        throw new InvalidDataException("Dispatch pin does not match its dependency.");
                }
            }
            if (calls.Count != 0) throw new InvalidDataException("Unbound workflow call.");
            foreach (var node in item.Nodes)
            {
                if (node.ActivityType == "elsa.intrinsic.setoutput") continue;
                if (registry.Find(node.ActivityType, node.ActivityTypeVersion) is not { Unavailable: null } registration ||
                    registration.Descriptor.Version != node.ActivityTypeVersion)
                    throw new InvalidDataException("Missing activity " + node.ActivityType);
                if (node.ActivityType == "ElsaScript.Function")
                {
                    var name = node.InputBindings["Identity"].LiteralValue!.Value.GetString();
                    var function = Language.Exports.SingleOrDefault(x => x.Identity == name && x.Function != null);
                    if (function == null || ScriptFunction.Digest(function) != node.InputBindings["Contract"].LiteralValue!.Value.GetString())
                        throw new InvalidDataException("Missing or changed function " + name);
                }
                if (node.ActivityType != "ElsaScript.Program") continue;
                foreach (var pin in node.Structure!.Payload.GetProperty("pins").Deserialize<ActivityPin?[]>(Json)!)
                {
                    if (pin == null) continue;
                    ScriptProgram.Resolve(registry, catalog.Exposure, pin);
                    if (pin.Workflow is { } call && (!ordered.TryGetValue(call.ArtifactId, out var selected) ||
                        !item.Dependencies.Any(d => d.ArtifactId == call.ArtifactId) ||
                        JsonSerializer.Serialize(call, Json) != JsonSerializer.Serialize(Describe(selected), Json)))
                        throw new InvalidDataException("Pinned workflow contract mismatch.");
                }
            }
            visiting.Remove(key);
            ordered.Add(key, item);
            return item;
        }
        var roots = bundle.Roots.Select(Visit).ToArray();
        if (roots.Select(x => x.Identity.DefinitionId).Distinct().Count() != roots.Length || ordered.Count != index.Count)
            throw new InvalidDataException("Duplicate definitions or unreachable artifacts in bundle.");
        return ordered.Values.ToArray();
    }

    // Callers supply an isolated staging store. The CLI exposes the directory only after all roots activate.
    public async Task InstallAsync(WorkflowBundle bundle, CancellationToken token = default)
    {
        var ordered = ValidateBundle(bundle);
        foreach (var root in ordered.Where(x => bundle.Roots.Contains(x.Identity.ArtifactId)))
            if (await authority.FindAsync(root.Identity.DefinitionId, "default", token) != null)
                throw new InvalidOperationException("Deploy into a fresh host.");
        await store.SaveBatchAsync(ordered, token);
        foreach (var root in ordered.Where(x => bundle.Roots.Contains(x.Identity.ArtifactId)))
            await ActivateAsync(root, 0, token);
    }

    // Called on the separate draft host. Nothing enters the connected host's publication catalog.
    public async Task<string> StartDraftAsync(WorkflowBundle bundle, System.Text.Json.Nodes.JsonObject inputs, CancellationToken token)
    {
        var ordered = ValidateBundle(bundle);
        var root = ordered.Single(x => x.Identity.ArtifactId == bundle.Roots.Single());
        var api = Api(root);
        var script = new PublishedScript(root, api.Parameters.Zip(api.Signature.Inputs).ToDictionary(p => p.First, p => p.Second));
        Validate(script, inputs);
        var slot = await authority.FindAsync(script.Id, "default", token);
        await store.SaveBatchAsync(ordered, token);
        if (referencesById.GetValueOrDefault(script.Id)?.Executable.ArtifactId != script.ArtifactId)
            await ActivateAsync(root, slot?.Revision ?? 0, token);
        return await StartAsync(script, inputs, token);
    }
}
