using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using ElsaScript;
using ElsaScript.Native;
using Microsoft.Extensions.DependencyInjection;

namespace Innovation;

public sealed record EventWait(string Id, string Frame, string Key, string? Stamp, string Description, int StateVersion, JsonElement State);

/// <summary>Adapter for the local Native harness. Uses public Elsa registrations in a fresh service scope per callback.</summary>
public sealed class RegisteredActivities(IServiceScopeFactory scopes) : IScriptExtension
{
    private static Shape TypeOf(string alias, string? collection, bool nullable = false)
    {
        Shape type = alias switch
        {
            "String" => new("String"), "Boolean" => new("Bool"),
            "Int32" or "Int64" => new("Int"), _ => throw new NotSupportedException($"Unsupported type {alias}.")
        };
        type = collection switch
        {
            null or "Single" => type, "Array" or "List" => type.Array(),
            _ => throw new NotSupportedException($"Unsupported collection {collection}.")
        };
        return type with { Optional = nullable };
    }

    private static string Key(string value) => JsonNamingPolicy.CamelCase.ConvertName(value);

    private static Export Describe(ActivityDescriptor d)
    {
        if (d.IsTrigger || d.Kind == ActivityKind.Composite || d.AccessesWorkflowState || d.Background != null ||
            d.ValueOutcomes != null || d.WaitsOnTimerOnly || d.Slots.Count != 0 ||
            d.SideEffects != SideEffectProfile.ReplaySafe || d.Inputs.Any(i => i.IsSensitive || i.IsCredential ||
                i.ConnectionType != null || i.WorkflowReference || i.DefaultSyntax != null))
            throw new NotSupportedException("This local host supports replay-safe leaves and event waits without external services.");
        foreach (var keys in new[] { d.Inputs.Select(i => Key(i.Key)), d.Outputs.Select(o => Key(o.Key)) })
            if (keys.Any(k => k.Length == 0 || char.IsAsciiDigit(k[0]) || k.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) ||
                keys.Distinct().Count() != keys.Count())
                throw new NotSupportedException("Ambiguous or unsupported field names.");
        var inputs = d.Inputs.ToDictionary(i => Key(i.Key), i => TypeOf(i.Type, i.CollectionKind, i.IsNullable));
        var fields = d.Outputs.ToDictionary(o => Key(o.Key), o => TypeOf(o.Type, o.CollectionKind, o.IsNullable || !o.IsRequired));
        if (d.Outcomes.Count > 1)
        {
            if (fields.ContainsKey("outcome")) throw new NotSupportedException("Reserved outcome field.");
            fields.Add("outcome", Shape.Choice([.. d.Outcomes]));
        }
        var scalar = d.Outputs.Count == 0 && d.Result != null && d.Result.Type != "Unit"
            ? TypeOf(d.Result.Type, d.Result.CollectionKind) : null;
        if (scalar != null && fields.Count > 0) fields.Add("result", scalar);
        var result = fields.Count > 0 ? Shape.Record(fields) : scalar ?? new("Unit");
        var named = Shape.Record(inputs);
        var optional = d.Inputs.Where(i => !i.Required || i.DefaultValue.HasValue).Select(i => Key(i.Key)).ToArray();
        if (optional.Length > 0) named = named with { Omittable = optional };
        Shape[] args = inputs.Count switch
        {
            0 => [], 1 when optional.Length == 0 => [inputs.Values.Single()], _ => [named]
        };
        var parts = d.Type.Split('.');
        var description = string.Join(" ", new[] { d.Presentation.Palette?.Description, d.Presentation.Description }
            .Concat(d.Inputs.Select(i => i.Description)).Where(s => s != null));
        var help = new CallHelp(args.Length == 0 ? [] : args[0].Fields != null ? ["inputs"] : [inputs.Keys.Single()],
            description, $"{d.Type} v{d.Version}");
        var contract = WorkflowSources.Digest(JsonSerializer.SerializeToUtf8Bytes(new
        {
            d.Type, d.Version, d.Kind, d.Inputs, d.Outputs, d.Result, d.Outcomes, d.SideEffects
        }));
        return new(parts[0], Key(parts[1]), d.Version, new(result,args), help, Activity:d.Type, Contract:contract, NamedInputs:inputs.Count == 0 ? null : named);
    }

    public void Register(Catalog catalog)
    {
        using var scope = scopes.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<IActivityRegistry>();
        foreach (var registration in registry.All)
        {
            var d = registration.Descriptor;
            // Mirror the registry's same-major selection. Never advertise an older contract if
            // the actual callback would resolve to a newer, unsupported implementation.
            if (!d.Presentation.IsDiscoverable || registry.Find(d.Type, d.Version)?.Descriptor.Version != d.Version) continue;
            try
            {
                if (registration.Unavailable is { } reason) throw new NotSupportedException(reason);
                catalog.Register(Describe(d));
            }
            catch (NotSupportedException e) { catalog.Unsupported[$"{d.Type}@{d.Version}"] = e.Message; }
        }
    }

    private static void Hydrate(IActivityImplementation instance, ActivityDescriptor d, Request request)
    {
        var properties = instance.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(p => p.GetCustomAttribute<ActivityInputAttribute>() != null)
            .ToDictionary(p => p.GetCustomAttribute<ActivityInputAttribute>()!.Key ?? p.Name);
        foreach (var input in d.Inputs)
        {
            if (!properties.TryGetValue(input.Key, out var property) || property.SetMethod?.IsPublic != true)
                throw new InvalidDataException($"No writable input for {d.Type}.{input.Key}.");
            JsonNode? value;
            if (request[0] is JsonObject named)
            {
                if (!named.TryGetPropertyValue(Key(input.Key), out value))
                {
                    if (input.DefaultValue is { } fallback) value = JsonNode.Parse(fallback.GetRawText());
                    else if (!input.Required) continue;
                    else throw new InvalidDataException($"Missing input {input.Key}.");
                }
            }
            else value = request[0];
            if (value == null && !input.IsNullable) throw new InvalidDataException($"Null input {input.Key}.");
            property.SetValue(instance, value?.Deserialize(property.PropertyType, JsonSerializerOptions.Web));
        }
    }

    public async Task<Answer?> Execute(Export item, Request request, Checkpoint run, EventWait? wait = null,
        JsonElement? payload = null, bool cancel = false)
    {
        if (item.Function != null)
        {
            var args = Enumerable.Range(0,item.Signature.Inputs.Length).Select(i => request[i]?.DeepClone()).ToArray();
            return new(item.Function(args));
        }
        await using var scope = scopes.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var registration = provider.GetRequiredService<IActivityRegistry>().Find(item.Activity!, item.Version);
        if (registration == null || registration.Unavailable != null || registration.Descriptor.Version != item.Version ||
            Describe(registration.Descriptor).Contract != item.Contract)
            throw new InvalidDataException($"Missing or incompatible registration {item.Identity}.");
        var d = registration.Descriptor;
        var instance = registration.Create(provider);
        try
        {
            Hydrate(instance, d, request);
            var context = new ActivityExecutionContext(run.RunId, request.Node, request.Frame, 0, $"{run.RunId}/{request.Frame}");
            ActivityTransition result;
            if (instance is IStatefulActivity stateful)
            {
                if (wait != null && wait.StateVersion != stateful.StateVersion)
                    throw new InvalidDataException("Activity state version changed.");
                if (cancel)
                {
                    var cancelled = await stateful.OnCancelled(context, wait!.State);
                    if (cancelled?.Effects?.Count > 0) throw new InvalidDataException("Unsupported cancellation effects.");
                    return null;
                }
                result = wait == null ? await stateful.ExecuteAsync(context, null) :
                    await stateful.ResumeAsync(context, wait.State, payload);
            }
            else if (instance is IActivity leaf && wait == null) result = await leaf.ExecuteAsync(context);
            else throw new InvalidDataException($"Unsupported callback for {item.Identity}.");
            if (result.Effects?.Count > 0) throw new InvalidDataException("This host cannot execute external effects.");
            run.History.Add($"{run.Now} registered {d.Type} {d.Version} {request.Frame} {result.Kind}");
            run.Invoked.Add($"{d.Type} v{d.Version}");
            if (result.Kind == ActivityTransitionKind.Suspend && instance is IStatefulActivity suspended &&
                result.State is { } state && result.Waits is [Wait.Event { MatchDeadline: null } ev])
            {
                run.Waits[request.Frame] = new(Guid.NewGuid().ToString("N"), request.Frame, ev.Key, ev.MatchStamp,
                    item.Help.Documentation, suspended.StateVersion, state.Clone());
                return null;
            }
            if (result.Kind == ActivityTransitionKind.Fault && result.Fault is { } fault)
                return Answer.Fail(fault.Code, fault.Message);
            if (result.Kind != ActivityTransitionKind.Complete)
                throw new InvalidDataException($"Unsupported {result.Kind} transition. Only single event waits are supported.");
            var value = result.Result is { } raw ? JsonNode.Parse(raw.GetRawText()) : null;
            if (item.Signature.Result.Fields == null) return new(item.Signature.Result.Name == "Unit" ? null : value);
            var output = new JsonObject();
            foreach (var field in d.Outputs)
            {
                var current = value;
                foreach (var key in (field.Path ?? Key(field.Key)).Split('.'))
                    current = current?[key];
                output[Key(field.Key)] = current?.DeepClone();
            }
            if (d.Outputs.Count == 0 && item.Signature.Result.Fields.ContainsKey("result")) output["result"] = value;
            if (d.Outcomes.Count > 1)
            {
                var selected = result.Outcomes ?? [result.Outcome ?? "Done"];
                if (selected.Count != 1 || !d.Outcomes.Contains(selected[0]))
                    throw new InvalidDataException($"Expected one declared outcome for {d.Type}.");
                output["outcome"] = selected[0];
            }
            return new(output);
        }
        finally
        {
            if (instance is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync();
            else if (instance is IDisposable disposable) disposable.Dispose();
        }
    }
}
