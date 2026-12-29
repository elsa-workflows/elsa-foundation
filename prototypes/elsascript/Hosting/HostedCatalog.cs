using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using ElsaScript.Activities;

namespace ElsaScript.Hosting;

internal sealed record ActivityPin(string Type, string Version, string Contract, bool Automatic, WorkflowContract? Workflow = null);

/// <summary>One catalog per application scope. A custom route replaces the matching registration's public name.</summary>
public sealed class HostedCatalog
{
    internal Dictionary<string, Route> Routes { get; } = new(StringComparer.Ordinal);
    internal ActivityExposure Exposure { get; }
    public Catalog Language { get; } = new();

    public HostedCatalog(IActivityRegistry registry, IEnumerable<Route> routes,
        IEnumerable<IScriptExtension> extensions, ActivityExposure exposure)
    {
        Exposure = exposure;
        foreach (var extension in extensions) extension.Register(Language);
        if (Language.Exports.Any(item => item.Activity != null))
            throw new InvalidOperationException("Register activities through the Elsa registry or a Route.");
        var reserved = new HashSet<string>(StringComparer.Ordinal) { "ElsaScript.Call", "ElsaScript.Program", "ElsaScript.Join", "ElsaScript.Delay", "ElsaScript.Function" };
        foreach (var route in routes)
        {
            var export = route.Export;
            var type = export.Activity ?? throw new ArgumentException("A route must select a registered activity.");
            var d = registry.Find(type, export.Version);
            reserved.Add(type);
            if (d == null || d.Unavailable != null || d.Descriptor.Version != export.Version || !exposure.Allows(d.Descriptor))
            {
                Language.Exclusions.Add((export.Module, export.Name), "This host does not expose the requested activity version.");
                continue;
            }
            Routes.Add(export.Identity, route);
            Language.Register(export with { Contract = ActivityCatalog.Digest(d.Descriptor) });
        }
        ActivityCatalog.Register(Language, registry, exposure, replaced: reserved);
        Language.Calls.Add("delay", new(new("Unit"), new Shape("Duration")));
    }
}

[Activity("ElsaScript.Function"), Elsa.Activities.Version("1.0.0"), ActivityOutcome("Done"), EffectFree]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class ScriptFunction(HostedCatalog catalog) : Activity<JsonElement>
{
    [ActivityInput, Required] public string Identity { get; set; } = "";
    [ActivityInput, Required] public string Contract { get; set; } = "";
    [ActivityInput, Required] public JsonElement Arguments { get; set; }

    internal static string Digest(Export item) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { item.Identity, item.Signature })));

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        var item = catalog.Language.Exports.SingleOrDefault(e => e.Identity == Identity);
        if (item?.Function == null) return new(Fault("MissingFunction", $"Missing pinned function '{Identity}'."));
        if (Digest(item) != Contract)
            return new(Fault("ChangedFunction", $"The contract for '{Identity}' has changed."));
        var arguments = Enumerable.Range(0, item.Signature.Inputs.Length)
            .Select(i => JsonNode.Parse(Arguments.GetProperty("arg" + i).GetRawText())).ToArray();
        var result = item.Function(arguments);
        if (!item.Signature.Result.Matches(result))
            return new(Fault("InvalidFunctionResult", $"The result of '{Identity}' does not match its contract."));
        return new(Complete(JsonSerializer.SerializeToElement(result)));
    }
}
