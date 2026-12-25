using ElsaScript.Activities;
using static ElsaScript.Activities.ActivityCatalog;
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
    public void Register(Catalog catalog)
    {
        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider;
        ActivityCatalog.Register(catalog, services.GetRequiredService<IActivityRegistry>(),
            services.GetService<ActivityExposure>() ?? ActivityExposure.Discoverable, allowWaiting: true);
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
            !registration.Descriptor.Presentation.IsDiscoverable ||
            !(provider.GetService<ActivityExposure>() ?? ActivityExposure.Discoverable).Allows(registration.Descriptor) ||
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
            return new(Project(item, d, value, result.Outcome, result.Outcomes));
        }
        finally
        {
            if (instance is IAsyncDisposable asyncDisposable) await asyncDisposable.DisposeAsync();
            else if (instance is IDisposable disposable) disposable.Dispose();
        }
    }
}
