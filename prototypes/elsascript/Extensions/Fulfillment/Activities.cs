using Elsa.Activities;

namespace Example.Fulfillment;

[Activity("Fulfillment.LabelParcel"), Elsa.Activities.Version("1.0.0"), EffectFree]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe), ActivityOutcome("Done")]
[ActivityPalette(Description = "Format a destination label for a parcel.")]
public sealed class LabelParcel : Activity<string>
{
    [ActivityInput, Required] public string Destination { get; set; } = "";
    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
        new(Complete($"Parcel to {Destination}"));
}

// Compatible, deliberately excluded by the sample application's policy.
[Activity("Fulfillment.InternalRate"), Elsa.Activities.Version("1.0.0"), EffectFree]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe), ActivityOutcome("Done")]
public sealed class InternalRate : Activity<long>
{
    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) => new(Complete(42));
}
