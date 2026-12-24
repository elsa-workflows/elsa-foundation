using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Primitives.Versioning;
using ElsaScript;
using ElsaScript.Native;
using Microsoft.Extensions.DependencyInjection;

namespace Innovation;

public sealed record ReleaseInfo(
    [property: Output(Key = "tag")] string Tag,
    [property: Output(Key = "prerelease")] bool Prerelease);

[Activity("Releases.ParseRelease"), Elsa.Activities.Version("1.0.0"), EffectFree]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe), ActivityOutcome("Done")]
[ActivityPalette(Description = "Validate a semantic version and return its Git tag and prerelease flag. No repository access.")]
public sealed class ParseRelease : Activity<ReleaseInfo>
{
    [ActivityInput(Key = "version", Description = "A semantic version such as 4.0.0-rc.2."), Required]
    public string Version { get; set; } = "";

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        ValueTask.FromResult(SemVer.TryParse(Version, out var value)
            ? Complete(new ReleaseInfo($"v{value}", value.Prerelease != null))
            : Fault("InvalidVersion", "Expected a semantic version such as 4.0.0-rc.2."));
}

/// <summary>One opt-in, pure leaf in the local host. The public registry supplies its contract and factory.</summary>
public static class RegisteredActivities
{
    private static readonly ServiceProvider Services = new ServiceCollection().AddActivity<ParseRelease>().BuildServiceProvider(true);
    public static readonly ActivityDescriptor Descriptor = Discover();
    public static readonly string Name = JsonNamingPolicy.CamelCase.ConvertName(Descriptor.Type.Split('.')[1]);

    private static ActivityDescriptor Discover()
    {
        using var scope = Services.CreateScope();
        var registration = scope.ServiceProvider.GetRequiredService<IActivityRegistry>().All.Single();
        var d = registration.Descriptor;
        if (registration.Unavailable != null || !d.Presentation.IsDiscoverable || !d.EffectFree ||
            d.Kind != ActivityKind.Leaf || d.SideEffects != SideEffectProfile.ReplaySafe ||
            d.Inputs is not [{ Required: true, Type: "String", IsSensitive: false }] || d.Outputs.Count == 0)
            throw new InvalidOperationException("Unsupported registered release activity.");
        return d;
    }

    public static void Install(Catalog catalog)
    {
        var d = Descriptor;
        Shape Map(string alias) => catalog.Types[alias switch
        {
            "String" => "String", "Boolean" => "Bool", _ => throw new InvalidOperationException("Unsupported input or output.")
        }];
        var result = Shape.Record(d.Outputs.ToDictionary(o => o.Key, o => Map(o.Type)));
        catalog.Calls.Add(Name, new(result, d.Inputs.Select(i => Map(i.Type)).ToArray()));
        catalog.Help.Add(Name, new(d.Inputs.Select(i => i.Key).ToArray(),
            $"{d.Presentation.Palette?.Description} {d.Inputs[0].Description}", $"{d.Type} v{d.Version}"));
    }

    internal static async Task<Answer> Execute(Request request, Checkpoint run)
    {
        using var scope = Services.CreateScope();
        var provider = scope.ServiceProvider;
        var registration = provider.GetRequiredService<IActivityRegistry>().Find(Descriptor.Type, Descriptor.Version);
        if (registration == null || registration.Unavailable != null || registration.Descriptor.Version != Descriptor.Version ||
            registration.Create(provider) is not ParseRelease activity)
            throw new InvalidOperationException("The selected release activity is unavailable.");
        activity.Version = request.Text(0);
        var context = new ActivityExecutionContext(run.RunId, request.Node, request.Frame, 0, $"{run.RunId}/{request.Frame}");
        var result = await ((IActivity)activity).ExecuteAsync(context);
        run.Invoked.Add($"{Descriptor.Type} v{Descriptor.Version}");
        run.History.Add($"{run.Now} registered {Descriptor.Type} {Descriptor.Version} {request.Frame} {result.Kind}");
        return result.Kind switch
        {
            ActivityTransitionKind.Complete => new(JsonNode.Parse(result.Result!.Value.GetRawText())),
            ActivityTransitionKind.Fault => Answer.Fail(result.Fault!.Code, result.Fault.Message),
            _ => throw new InvalidOperationException("Expected a single, synchronous activity result.")
        };
    }
}
