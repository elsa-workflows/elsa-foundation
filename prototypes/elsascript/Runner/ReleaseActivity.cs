using Elsa.Activities;
using Elsa.Primitives.Versioning;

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
