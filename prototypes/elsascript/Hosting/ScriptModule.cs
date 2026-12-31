using ElsaScript.Activities;
using Elsa.Primitives.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using ElsaScript.Native;
using Microsoft.Extensions.DependencyInjection;

namespace ElsaScript.Hosting;

public sealed record Argument(string Input, int Index, string? Member = null, bool Literal = false, bool Whole = false);
public sealed record FailureOutcome(string Outcome, string Code, string Message);
public sealed record Route(Export Export, Argument[] Arguments, IReadOnlyDictionary<string, object>? Constants = null, FailureOutcome? Failure = null);
public sealed record PublishedScript(WorkflowExecutable Executable, IReadOnlyDictionary<string, Shape> Parameters)
{
    public string ArtifactId => Executable.Identity.ArtifactId;
    public string Id => Executable.Identity.DefinitionId;
}

public static class ScriptModule
{
    public static IServiceCollection AddElsaScript(this IServiceCollection services, ActivityExposure? exposure = null) =>
        services.AddActivity<ScriptCall>().AddActivity<ScriptProgram>().AddActivity<ScriptJoin>().AddActivity<ScriptDelay>().AddActivity<ScriptFunction>()
            .AddSingleton(exposure ?? ActivityExposure.Discoverable).AddScoped<HostedCatalog>().AddScoped<ScriptDirectory>();
}

/// <summary>One explicit publication boundary. Resume reads the artifact, never a mutable file.</summary>
public sealed partial class ScriptDirectory(IActivityRegistry registry, HostedCatalog catalog, IWorkflowExecutableStore store,
    IWorkflowActivationAuthority authority, IWorkflowActivationCoordinator activation, IWorkflowStartDispatcher dispatcher,
    IWorkflowExecutableSourceReferenceReader references, WorkflowExposure? exposure = null)
{
    public Catalog Language => catalog.Language;

    public PublishedScript Compile(string source, string entry, string? assignedVersion = null)
    {
        var script = Script.Compile(source, Language);
        if (!script.Workflows.TryGetValue(entry, out var definition)) throw new ScriptError(new(1,1), $"Missing entry '{entry}'.");
        if (definition.Id == null) throw new ScriptError(definition.At, "Add @id to publish this workflow.");
        if (assignedVersion != null && (!SemVer.TryParse(assignedVersion, out _) ||
            definition.Version != null && definition.Version != assignedVersion))
            throw new ScriptError(definition.At, "Version does not match the release.");
        return Build(source, script, definition with { Version = assignedVersion ?? definition.Version });
    }

    /// <summary>Assign a local identity only when the entry has none. Keep the source and all locations intact.</summary>
    public PublishedScript CompileLocal(string source, string entry, string fallbackId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fallbackId);
        var script = Script.Compile(source, Language);
        if (!script.Workflows.TryGetValue(entry, out var definition)) throw new ScriptError(new(1,1), $"Missing entry '{entry}'.");
        return Build(source, script, definition.Id == null ? definition with { Id = fallbackId } : definition);
    }

    private static readonly ValueProtectionPolicy Inline = ValueProtectionPolicy.InstanceInline;
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public IReadOnlyDictionary<string, PublishedScript> Discover(string directory)
    {
        var scripts = new Dictionary<string, PublishedScript>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory, "*.elsa").Order(StringComparer.Ordinal))
        {
            if (Path.GetFileName(file).StartsWith('.')) continue;
            if (new FileInfo(file).LinkTarget != null) throw new InvalidDataException($"Symbolic link in script directory: {file}");
            var source = File.ReadAllText(file);
            var script = Script.Compile(source, Language);
            foreach (var definition in script.Workflows.Values.Where(w => w.Id != null))
            {
                if (!scripts.TryAdd(definition.Id!, Build(source, script, definition)))
                    throw new InvalidDataException($"Duplicate @id '{definition.Id}' in {file}.");
            }
        }
        if (scripts.Count == 0) throw new InvalidDataException("No .elsa workflow with @id found.");
        return scripts;
    }

    private PublishedScript Build(string source, Script script, Definition entry)
    {
        var serial = 0;
        var edges = new List<(string Node, WorkflowContract Contract)>();
        var root = Frame("root", entry.Body, null);
        // The local host has no Git ledger. Reuse an identical publication, otherwise take the next major.
        referencesById.TryGetValue(entry.Id!, out var previous);
        var api = new WorkflowApi(entry.Name, entry.Parameters.Keys.ToArray(), script.Signatures[entry.Name]);
        string Hash(string version) => WorkflowBundle.ContentId(entry.Id!, version, root, api);
        var release = entry.Version ?? previous?.Executable.ArtifactVersion ?? "1.0.0";
        var hash = Hash(release);
        if (entry.Version == null && previous != null && previous.Executable.ArtifactId != hash)
        {
            if (!SemVer.TryParse(release, out var current) || current.Major == int.MaxValue)
                throw new ScriptError(entry.At, "Choose an explicit publication version.");
            release = $"{current.Major + 1}.0.0";
            hash = Hash(release);
        }
        var identity = new WorkflowExecutableIdentity(hash, entry.Id!, entry.Id + "-" + hash, release, "sha256:" + hash);
        var dependencies = edges.GroupBy(e => e.Contract.ArtifactId).Select(g =>
            new WorkflowExecutableDependency(g.Key, g.First().Contract.ArtifactHash, g.Select(e => e.Node).ToArray())).ToArray();
        var executable = new WorkflowExecutable(identity, root, new Dictionary<string, WorkflowExecutableResumeTarget>(),
            DateTimeOffset.UnixEpoch, api.Metadata(),
            new WorkflowExecutableInputContract(1, [new WorkflowDeclaredInput("arguments", new TypeReference("Object"), true)]),
            dependencies, null, null, new IncidentStrategyReference("Fault", "1"));
        return new(executable, entry.Parameters.Keys.Zip(script.Signatures[entry.Name].Inputs).ToDictionary(p => p.First, p => p.Second));

        string NextId(Location at) => ++serial <= 10_000 ? "script" + serial :
            throw new ScriptError(at, "Expanded workflow exceeds 10,000 nodes.");

        ExecutableNode Join(string key, Syntax site, string parent)
        {
            var map = site.Kind == Kind.Map;
            var spec = new JoinSpec(site.Keys, map ? site.Name : null, site.Limit);
            var bodies = map ? [site.Parts[1]] : site.Parts;
            var branches = bodies.Select(b => Frame(NextId(b.At), b, key)).ToList();
            var payload = JsonSerializer.SerializeToElement(new JoinPlan(spec, ["arg0"]), Json);
            return Node(key, "ElsaScript.Join", "1.0.0", [Variable("Arguments", "arg0", parent)],
                [new("Branches", branches)], new("elsascript.join", "1.0.0", payload));
        }

        ExecutableNode Frame(string key, Syntax body, string? parent)
        {
            var (tape, sites) = Lowering.Scope(script, body);
            var children = new List<ExecutableNode>();
            var mappings = new List<Argument[]>();
            var failures = new List<FailureOutcome?>();
            var pins = new List<ActivityPin?>();
            foreach (var op in tape.Where(op => op.Code is Op.Call or Op.Fork))
            {
                var childId = NextId(op.At);
                if (op.Code == Op.Fork || script.Definitions.ContainsKey(op.Name))
                {
                    children.Add(op.Code == Op.Fork ? Join(childId, sites[op.N], key)
                        : Frame(childId, script.Definitions[op.Name].Body, key));
                    pins.Add(null);
                    failures.Add(null);
                    mappings.Add([]);
                    continue;
                }
                string type = "ElsaScript.Delay", version = "1.0.0";
                Argument[] args = [new("Milliseconds", 0)];
                IReadOnlyDictionary<string, object>? constants = null;
                FailureOutcome? failure = null;
                bool automatic = false;
                var export = script.Bindings.GetValueOrDefault(op.Name);
                if (export?.Workflow is { } callTarget)
                {
                    if (callTarget.Id == entry.Id || !referencesById.TryGetValue(callTarget.Id, out var reference) ||
                        reference.Executable.ArtifactId != callTarget.ArtifactId)
                        throw new ScriptError(op.At, "A workflow must call another accessible published definition.");
                    const string callType = "ElsaScript.Call";
                    var d = registry.Find(callType, version)?.Descriptor ?? throw new InvalidOperationException("Missing call activity.");
                    pins.Add(new(callType, version, ActivityCatalog.Digest(d), false, callTarget));
                    mappings.Add([new("Arguments", 0, Whole: true)]);
                    failures.Add(null);
                    edges.Add((childId, callTarget));
                    children.Add(Node(childId, callType, version,
                        [Literal("Target", callTarget.Id, "String"), Variable("Arguments", "arg0", key)],
                        metadata: new Dictionary<string, string> {
                            [WorkflowReferencePin.MetadataPrefix + "Target"] = JsonSerializer.Serialize(reference, Json) }));
                    continue;
                }
                if (export?.Function != null)
                {
                    type = "ElsaScript.Function";
                    args = [new("Arguments", 0, Whole: true)];
                    constants = new Dictionary<string, object>
                    {
                        ["Identity"] = export.Identity, ["Contract"] = ScriptFunction.Digest(export)
                    };
                }
                else if (export?.Activity is { } activity)
                {
                    type = activity;
                    version = export.Version;
                    if (catalog.Routes.TryGetValue(export.Identity, out var route))
                    {
                        args = route.Arguments;
                        constants = route.Constants;
                        failure = route.Failure;
                    }
                    else automatic = true;
                }
                else if (op.Name != "delay") throw new ScriptError(op.At, $"Unsupported hosted call '{op.Name}'.");
                var registration = registry.Find(type, version);
                if (registration == null || registration.Unavailable != null || registration.Descriptor.Version != version)
                    throw new ScriptError(op.At, $"Missing exact activity {type} v{version}.");
                var descriptor = registration.Descriptor;
                var digest = ActivityCatalog.Digest(descriptor);
                if (export?.Activity != null && export.Contract != digest)
                    throw new ScriptError(op.At, $"The registered contract changed for {type} v{version}.");
                pins.Add(new(type, version, digest, automatic));
                if (automatic)
                {
                    var call = sites[op.N];
                    var fields = call.Parts.Length > 0 ? script.Expressions[call.Parts[0]].Fields : null;
                    args = descriptor.Inputs.Where(d => fields == null || fields.ContainsKey(ActivityCatalog.Key(d.Key)))
                        .Select(d => new Argument(d.Key, 0, fields == null ? null : ActivityCatalog.Key(d.Key))).ToArray();
                }
                if (args.Any(a => !a.Whole && (a.Index < 0 || a.Index >= op.Keys!.Length)))
                    throw new ScriptError(op.At, $"Invalid argument mapping for {type} v{version}.");
                var argsAtRuntime = args.Where(a => !a.Literal).ToArray();
                var inputs = argsAtRuntime.Select((a, i) => Variable(a.Input, "arg" + i, key)).ToList();
                foreach (var argument in args.Where(a => a.Literal))
                {
                    var call = sites[op.N];
                    var value = call.Parts[argument.Index];
                    if (argument.Member != null)
                    {
                        var index = Array.IndexOf(value.Keys, argument.Member);
                        if (value.Kind != Kind.Record || index < 0)
                            throw new ScriptError(value.At, $"Supply a fixed record with '{argument.Member}'.");
                        value = value.Parts[index];
                    }
                    if (value.Kind != Kind.Literal || value.Value == null)
                        throw new ScriptError(value.At, $"Supply a fixed literal for {argument.Input}.");
                    inputs.Add(Literal(argument.Input, value.Value, value.Name));
                }
                if (constants != null) inputs.AddRange(constants.Select(pair => Literal(pair.Key, pair.Value)));
                if (inputs.Select(i => i.InputKey).Distinct().Count() != inputs.Count ||
                    inputs.Any(i => !descriptor.Inputs.Any(d => d.Key == i.InputKey)) ||
                    descriptor.Inputs.Any(d => d.Required && !d.DefaultValue.HasValue && inputs.All(i => i.InputKey != d.Key)))
                    throw new ScriptError(op.At, $"Input contract mismatch for {type} v{version}.");
                if (failure != null && !descriptor.Outcomes.Contains(failure.Outcome))
                    throw new ScriptError(op.At, $"Unknown failure outcome '{failure.Outcome}' for {type}.");
                failures.Add(failure);
                mappings.Add(argsAtRuntime);
                children.Add(Node(childId, type, version, inputs));
            }
            if (parent == null)
            {
                var bindings = new[] { Literal(WorkflowIntrinsicInputKeys.Name, "result", "String"),
                    Variable(WorkflowIntrinsicInputKeys.Value, "arg0", key) };
                children.Add(new("result", "result", "elsa.intrinsic.setoutput", "1.0.0", WellKnownRuntimeActivityConsumers.Intrinsic,
                    JsonSerializer.SerializeToElement(new { kind = "SetOutput", schemaVersion = "1.0.0" }),
                    bindings.ToDictionary(i => i.InputKey), new Dictionary<string, string>(), intrinsicKind: WorkflowIntrinsicKind.SetOutput));
            }
            var plan = new Plan(parent == null ? source : null, entry.Name, tape, [.. mappings], [.. failures], [.. pins],
                [.. Enumerable.Range(0, Math.Max(1, mappings.Select(m => m.Length).DefaultIfEmpty().Max())).Select(i => "arg" + i)],
                parent == null ? [.. script.Bindings.Values.Select(b => b.Identity).Order(StringComparer.Ordinal)] : []);
            RuntimeInputBinding input = parent != null ? Variable("Arguments", "arg0", parent) :
                new("Arguments", new ValueTypeDescriptor("Object"), Inline, RuntimeInputBindingSource.WorkflowRequest,
                    workflowRequest: new RuntimeWorkflowRequestReference("arguments"));
            return Node(key, "ElsaScript.Program", "1.0.0", [input],
                [new("Steps", children)], new("elsascript.program", "1.0.0", JsonSerializer.SerializeToElement(plan, Json)));
        }
    }

    public async Task PublishAsync(PublishedScript script, CancellationToken token = default)
    {
        var executable = script.Executable;
        var id = executable.Identity;
        var slot = await authority.FindAsync(id.DefinitionId, "default", token);
        var current = await references.ListAllByDefinitionAsync(id.DefinitionId, WorkflowExecutableReferenceScope.Published,
            liveOnly: true, now: DateTimeOffset.UtcNow, token);
        var active = current.SingleOrDefault(x => x.ActivationId != null && x.ActivationId == slot?.ActiveActivationId);
        if (active?.ArtifactId == id.ArtifactId) return;
        if (active != null && SemVer.TryParse(active.ArtifactVersion, out var previous) &&
            (!SemVer.TryParse(id.ArtifactVersion, out var next) || next <= previous))
            throw new InvalidOperationException($"Changed {id.DefinitionId} needs a version higher than {active.ArtifactVersion}.");
        foreach (var edge in executable.Dependencies)
        {
            var target = referencesById.Values.Single(p => p.Executable.ArtifactId == edge.ArtifactId);
            var live = await references.FindAsync(target.Source.SourceReferenceId, token);
            if (live == null || live.ArtifactId != edge.ArtifactId || !live.IsLive(DateTimeOffset.UtcNow))
                throw new InvalidOperationException("The selected workflow changed. Refresh the parent before publishing.");
        }
        await store.SaveAsync(executable, token);
        await ActivateAsync(executable, slot?.Revision ?? 0, token);
    }

    private async Task ActivateAsync(WorkflowExecutable executable, long revision, CancellationToken token)
    {
        var id = executable.Identity;
        var now = DateTimeOffset.UtcNow;
        var reference = new WorkflowExecutableSourceReference("elsascript", id.ArtifactId, "definition", id.DefinitionId,
            id.ArtifactVersion, id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published);
        var result = await activation.ActivateAsync(new(executable, reference, "default", Guid.NewGuid().ToString("N"),
            WorkflowActivationSource.Publishing, revision), token);
        if (!result.Succeeded) throw new InvalidOperationException(result.Diagnostic);
    }

    private static void Validate(PublishedScript script, JsonObject arguments)
    {
        if (script.Parameters.Count != arguments.Count || script.Parameters.Any(p => !arguments.ContainsKey(p.Key) || !p.Value.Matches(arguments[p.Key])))
            throw new ArgumentException("Arguments do not match the published script.");
    }

    public async Task<string> PublishAndStartAsync(PublishedScript script, JsonObject arguments, CancellationToken token = default)
    {
        Validate(script, arguments);
        await PublishAsync(script, token);
        return await StartAsync(script, arguments, token);
    }

    public async Task<string> StartAsync(PublishedScript script, JsonObject arguments, CancellationToken token = default)
    {
        Validate(script, arguments);
        var receipt = await dispatcher.DispatchAsync(new(script.ArtifactId, "elsascript",
            inputs: new Dictionary<string, object?> { ["arguments"] = JsonSerializer.SerializeToElement(arguments) },
            runKind: WorkflowRunKind.PublishedRun, provenanceRequirement: WorkflowExecutableProvenanceRequirement.RequireLiveReference), cancellationToken: token);
        if (receipt.CommandDispatch.Status != WorkflowExecutionCommandDispatchStatus.Accepted)
            throw new InvalidOperationException(receipt.CommandDispatch.ToString());
        return receipt.WorkflowExecutionId;
    }

    private static ExecutableNode Node(string key, string type, string version, List<RuntimeInputBinding> inputs,
        ExecutableChildSlot[]? slots = null, ExecutableActivityStructure? structure = null, IReadOnlyDictionary<string, string>? metadata = null) =>
        new(key, key, type, version, ActivityRegistry.CatalogConsumer, JsonSerializer.SerializeToElement(new { }),
            inputs.ToDictionary(i => i.InputKey), metadata ?? new Dictionary<string, string>(), slots, structure);

    private static RuntimeInputBinding Variable(string key, string name, string scope) =>
        new(key, new ValueTypeDescriptor("Object"), Inline, RuntimeInputBindingSource.VariableRead, variable: new RuntimeVariableReference(name, scope));

    private static RuntimeInputBinding Literal(string key, object value, string alias = "Object") =>
        new(key, new ValueTypeDescriptor(alias), Inline, RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Inline(new ValueTypeDescriptor(alias), JsonSerializer.SerializeToElement(value), Inline));
}
