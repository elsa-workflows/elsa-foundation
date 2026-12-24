using System.Security.Cryptography;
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

public sealed record Argument(string Input, int Index, string? Member = null, bool Literal = false);
public sealed record FailureOutcome(string Outcome, string Code, string Message);
public sealed record Route(Export Export, Argument[] Arguments, IReadOnlyDictionary<string, object>? Constants = null, FailureOutcome? Failure = null);
public sealed record PublishedScript(WorkflowExecutable Executable, IReadOnlyDictionary<string, Shape> Parameters)
{
    public string ArtifactId => Executable.Identity.ArtifactId;
    public string Id => Executable.Identity.DefinitionId;
}

public static class ScriptModule
{
    public static IServiceCollection AddElsaScript(this IServiceCollection services) =>
        services.AddActivity<ScriptProgram>().AddActivity<ScriptDelay>().AddScoped<ScriptDirectory>();
}

/// <summary>One explicit publication boundary. Resume reads the artifact, never a mutable file.</summary>
public sealed class ScriptDirectory(IActivityRegistry registry, IEnumerable<Route> routes,
    IEnumerable<IScriptExtension> extensions, IWorkflowExecutableStore store,
    IWorkflowActivationAuthority authority, IWorkflowActivationCoordinator activation, IWorkflowStartDispatcher dispatcher)
{
    private static readonly ValueProtectionPolicy Inline = ValueProtectionPolicy.InstanceInline;
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public IReadOnlyDictionary<string, PublishedScript> Discover(string directory)
    {
        var catalog = new Catalog();
        var installed = routes.ToDictionary(r => r.Export.Identity, StringComparer.Ordinal);
        foreach (var e in extensions) e.Register(catalog);
        foreach (var route in installed.Values) catalog.Register(route.Export);
        catalog.Calls.Add("delay", new(new("Unit"), new Shape("Duration")));
        var scripts = new Dictionary<string, PublishedScript>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory, "*.elsa").Order(StringComparer.Ordinal))
        {
            var source = File.ReadAllText(file);
            var script = Script.Compile(source, catalog);
            foreach (var definition in script.Workflows.Values.Where(w => w.Id != null))
            {
                if (!scripts.TryAdd(definition.Id!, Build(source, script, definition, installed)))
                    throw new InvalidDataException($"Duplicate @id '{definition.Id}' in {file}.");
            }
        }
        if (scripts.Count == 0) throw new InvalidDataException("No .elsa workflow with @id found.");
        return scripts;
    }

    private PublishedScript Build(string source, Script script, Definition entry, Dictionary<string, Route> installed)
    {
        var tape = new Lowering(script, (id, _, _) => Kernel.Native.Wf.Node<ScriptFrame>(id)).Sequential(entry.Name);
        var children = new List<ExecutableNode>();
        var mappings = new List<Argument[]>();
        var failures = new List<FailureOutcome?>();
        foreach (var op in tape.Where(op => op.Code is Op.Call or Op.Fork))
        {
            if (op.Code == Op.Fork || script.Workflows.ContainsKey(op.Name))
                throw new ScriptError(op.At, "This host supports sequential entries without workflow calls.");
            string type = "ElsaScript.Delay", version = "1.0.0";
            Argument[] args = [new("Milliseconds", 0)];
            IReadOnlyDictionary<string, object>? constants = null;
            FailureOutcome? failure = null;
            if (op.Name != "delay")
            {
                if (!script.Bindings.TryGetValue(op.Name, out var export) || !installed.TryGetValue(export.Identity, out var route))
                    throw new ScriptError(op.At, $"No installed activity route for '{op.Name}'.");
                type = export.Activity!;
                version = export.Version;
                args = route.Arguments;
                constants = route.Constants;
                failure = route.Failure;
            }
            var registration = registry.Find(type, version);
            if (registration == null || registration.Unavailable != null || registration.Descriptor.Version != version)
                throw new ScriptError(op.At, $"Missing exact activity {type} v{version}.");
            var descriptor = registration.Descriptor;
            if (args.Any(a => a.Index < 0 || a.Index >= op.Keys!.Length))
                throw new ScriptError(op.At, $"Invalid argument mapping for {type} v{version}.");
            var argsAtRuntime = args.Where(a => !a.Literal).ToArray();
            var inputs = argsAtRuntime.Select((a, i) => Variable(a.Input, "arg" + i)).ToList();
            foreach (var argument in args.Where(a => a.Literal))
            {
                var call = script.Expressions.Keys.Single(x => x.Kind == Kind.Call && x.Name == op.Name && x.At == op.At);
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
            children.Add(Node("step" + op.N, type, version, inputs));
        }
        var bindings = new[] { Literal(WorkflowIntrinsicInputKeys.Name, "result", "String"), Variable(WorkflowIntrinsicInputKeys.Value, "arg0") };
        children.Add(new("result", "result", "elsa.intrinsic.setoutput", "1.0.0", WellKnownRuntimeActivityConsumers.Intrinsic,
            JsonSerializer.SerializeToElement(new { kind = "SetOutput", schemaVersion = "1.0.0" }),
            bindings.ToDictionary(i => i.InputKey), new Dictionary<string, string>(), intrinsicKind: WorkflowIntrinsicKind.SetOutput));
        var imports = script.Bindings.Values.Select(b => b.Identity).Order(StringComparer.Ordinal).ToArray();
        var plan = new Plan(source, entry.Name, [.. entry.Parameters.Keys], tape, [.. mappings], [.. failures],
            [.. Enumerable.Range(0, Math.Max(1, mappings.Select(m => m.Length).DefaultIfEmpty().Max())).Select(i => "arg" + i)], imports);
        var root = Node("root", "ElsaScript.Program", "1.0.0",
            [new("Arguments", new ValueTypeDescriptor("Object"), Inline, RuntimeInputBindingSource.WorkflowRequest,
                workflowRequest: new RuntimeWorkflowRequestReference("arguments"))],
            [new("Steps", children)], new("elsascript.program", "1.0.0", JsonSerializer.SerializeToElement(plan, Json)));
        var hash = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { compiler = "0.5", root }, Json)));
        var identity = new WorkflowExecutableIdentity(hash, entry.Id!, entry.Id + "-" + hash, entry.Version ?? "1", "sha256:" + hash);
        var executable = new WorkflowExecutable(identity, root, new Dictionary<string, WorkflowExecutableResumeTarget>(),
            DateTimeOffset.UnixEpoch, new Dictionary<string, string>(),
            new WorkflowExecutableInputContract(1, [new WorkflowDeclaredInput("arguments", new TypeReference("Object"), true)]),
            null, null, null, new IncidentStrategyReference("Fault", "1"));
        return new(executable, entry.Parameters.Keys.Zip(script.Signatures[entry.Name].Inputs).ToDictionary(p => p.First, p => p.Second));
    }

    public async Task PublishAsync(PublishedScript script, CancellationToken token = default)
    {
        var executable = script.Executable;
        var id = executable.Identity;
        await store.SaveAsync(executable, token);
        var now = DateTimeOffset.UtcNow;
        var reference = new WorkflowExecutableSourceReference("elsascript", id.ArtifactId, "definition", id.DefinitionId,
            id.ArtifactVersion, id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published);
        var slot = await authority.FindAsync(id.DefinitionId, "default", token);
        var result = await activation.ActivateAsync(new(executable, reference, "default", Guid.NewGuid().ToString("N"),
            WorkflowActivationSource.Publishing, slot?.Revision ?? 0), token);
        if (!result.Succeeded) throw new InvalidOperationException(result.Diagnostic);
    }

    public async Task<string> StartAsync(PublishedScript script, JsonObject arguments, CancellationToken token = default)
    {
        if (script.Parameters.Count != arguments.Count || script.Parameters.Any(p => !arguments.ContainsKey(p.Key) || !p.Value.Matches(arguments[p.Key])))
            throw new ArgumentException("Arguments do not match the published script.");
        var receipt = await dispatcher.DispatchAsync(new(script.ArtifactId, "elsascript",
            inputs: new Dictionary<string, object?> { ["arguments"] = JsonSerializer.SerializeToElement(arguments) },
            runKind: WorkflowRunKind.PublishedRun, provenanceRequirement: WorkflowExecutableProvenanceRequirement.RequireLiveReference), cancellationToken: token);
        if (receipt.CommandDispatch.Status != WorkflowExecutionCommandDispatchStatus.Accepted)
            throw new InvalidOperationException(receipt.CommandDispatch.ToString());
        return receipt.WorkflowExecutionId;
    }

    private static ExecutableNode Node(string key, string type, string version, List<RuntimeInputBinding> inputs,
        ExecutableChildSlot[]? slots = null, ExecutableActivityStructure? structure = null) =>
        new(key, key, type, version, ActivityRegistry.CatalogConsumer, JsonSerializer.SerializeToElement(new { }),
            inputs.ToDictionary(i => i.InputKey), new Dictionary<string, string>(), slots, structure);

    private static RuntimeInputBinding Variable(string key, string name) =>
        new(key, new ValueTypeDescriptor("Object"), Inline, RuntimeInputBindingSource.VariableRead, variable: new RuntimeVariableReference(name, "root"));

    private static RuntimeInputBinding Literal(string key, object value, string alias = "Object") =>
        new(key, new ValueTypeDescriptor(alias), Inline, RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Inline(new ValueTypeDescriptor(alias), JsonSerializer.SerializeToElement(value), Inline));
}
