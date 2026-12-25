using System.Text.Json.Nodes;
using Elsa.Primitives.Versioning;

namespace ElsaScript;

/// <summary>Names are contextual. Only an explicit import adds them to a document.</summary>
public sealed record Import(string Module, string Name, string Alias, string? Version, Location At);
public sealed record ChildSlot(string Name, string Label, bool Required = false);
public sealed record BlockCall(Location At, Syntax[] Arguments, IReadOnlyDictionary<string, Syntax> Children)
{
    // '$' is not a legal character in a source identifier.
    public string Local(string hint) => $"$block{At.Line}_{At.Column}_{hint}";
}
public sealed record BlockDefinition(string Label, ChildSlot[] Slots, Func<BlockCall, Syntax> Expand);
public sealed record WorkflowContract(string Id, string Name, string Version, string[] Parameters, Signature Signature,
    string ArtifactId, string ArtifactHash)
{
    public Export Export() => new("workflow:" + Id, Name, Version, Signature,
        new(Parameters, $"Call published workflow {Id} v{Version} and wait for its result.", "Workflow"),
        Contract: ArtifactHash) { Workflow = this };
}
public sealed record Export(string Module, string Name, string Version, Signature Signature, CallHelp Help,
    BlockDefinition? Block = null, Func<IReadOnlyList<JsonNode?>, JsonNode?>? Function = null,
    string? Activity = null, string? Contract = null, Shape? NamedInputs = null)
{
    public WorkflowContract? Workflow { get; init; }
    public string Identity => $"{Module}/{Name}@{Version}";
}

public interface IScriptExtension
{
    void Register(Catalog catalog);
}

public sealed partial class Catalog
{
    public Dictionary<(string Module, string Name), string> Exclusions { get; } = new();
    private readonly List<Export> exports = [];
    public IReadOnlyList<Export> Exports => exports;
    public Dictionary<string, Export> Bound { get; } = new();
    public void Register(Export item)
    {
        if (string.IsNullOrWhiteSpace(item.Module) || item.Module.Any(c => c is '@' or '"' or '\\' || char.IsControl(c)) ||
            !Identifier(item.Name) || !SemVer.TryParse(item.Version, out _) ||
            item.Block is { } block && (block.Slots.Count(s => s.Name == "body" && s.Required) != 1 ||
                block.Slots.Any(s => !Identifier(s.Name)) || block.Slots.Select(s => s.Name).Distinct().Count() != block.Slots.Length) ||
            item.Module.StartsWith("workflow:", StringComparison.Ordinal) != (item.Workflow != null) ||
            item.Workflow is { } api && (item.Module != "workflow:" + api.Id || api.Name != item.Name || api.Version != item.Version ||
                api.Signature != item.Signature || api.Parameters.Length != api.Signature.Inputs.Length ||
                api.Parameters.Distinct().Count() != api.Parameters.Length || api.Parameters.Any(p => !Identifier(p)) ||
                string.IsNullOrWhiteSpace(api.ArtifactId) || string.IsNullOrWhiteSpace(api.ArtifactHash)) ||
            exports.Any(e => e.Identity == item.Identity) ||
            new object?[] { item.Block, item.Function, item.Activity, item.Workflow }.Count(v => v != null) != 1)
            throw new ArgumentException($"Invalid or duplicate export '{item.Identity}'.");
        exports.Add(item);

        static bool Identifier(string name) => name.Length > 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_') &&
            name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
    }

    internal static SemVer VersionOf(string value) => SemVer.TryParse(value, out var version) ? version :
        throw new ArgumentException($"Invalid semantic version '{value}'.");

    public Catalog Bind(IEnumerable<Import> imports)
    {
        var result = new Catalog();
        foreach (var (name,type) in Types) result.Types[name] = type;
        result.exports.AddRange(exports);
        foreach (var (key,reason) in Unsupported) result.Unsupported.Add(key, reason);
        foreach (var (name,sig) in Calls) result.Calls.Add(name, sig);
        foreach (var (name,doc) in Help) result.Help.Add(name, doc);
        foreach (var (name,item) in Bound) result.Bound.Add(name, item);
        foreach (var import in imports)
        {
            if (result.Calls.ContainsKey(import.Alias) || import.Alias == "values")
                throw new ScriptError(import.At, $"'{import.Alias}' already exists. Import with a different alias.");
            var matches = exports.Where(e => e.Module == import.Module && e.Name == import.Name)
                .Select(e => (Item:e, Version:Parse(e.Version))).OrderByDescending(e => e.Version).ToArray();
            if (import.Version != null)
            {
                var exact = import.Module.StartsWith("workflow:", StringComparison.Ordinal) && import.Version.StartsWith('=');
                var min = Parse(exact ? import.Version[1..] : import.Version);
                matches = matches.Where(e => exact ? e.Item.Version == import.Version[1..] :
                    e.Version.Major == min.Major && e.Version >= min).ToArray();
            }
            if (matches.Length == 0 && Exclusions.TryGetValue((import.Module, import.Name), out var reason))
                throw new ScriptError(import.At, $"No compatible export '{import.Name}' from '{import.Module}'. {reason}");
            if (matches.Length == 0)
                throw new ScriptError(import.At, $"No compatible export '{import.Name}' from '{import.Module}' {import.Version}.");
            if (matches.Any(e => e.Version.Major != matches[0].Version.Major))
                throw new ScriptError(import.At, $"Choose a major version using '{import.Module}@{matches[0].Version}'.");
            var item = matches[0].Item;
            result.Bound.Add(import.Alias, item);
            result.Calls.Add(import.Alias, item.Signature);
            result.Help.Add(import.Alias, item.Help);
            SemVer Parse(string s) => SemVer.TryParse(s, out var version) ? version :
                throw new ScriptError(import.At, $"Invalid semantic version '{s}'.");
        }
        return result;
    }
}
