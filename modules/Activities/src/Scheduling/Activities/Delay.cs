using Elsa.Activities.Composition;
using System.Text.Json;
using Elsa.Primitives.Models;

namespace Elsa.Activities.Scheduling.Activities;

/// <summary>Suspends the run for a relative duration and completes when its durable timer fires.</summary>
// ReplaySafe: the body only sets a timer, so running it again from the same commit sets the same wait. Without the profile
// the engine commits once more before every Delay, to protect an outside effect that it does not have.
[RefusesSecretBinding(nameof(Duration), SecretBindingRefusalReason.PersistedByActivity)]
[Activity("Elsa.Delay", Icon = "Hourglass")]
[ActivityOutcome("Done")]
[Characteristic<MayHaveExternalEffects>(false, "No direct external effect.")]
[Characteristic<MayStartWorkflow>(false, "Does not directly start a workflow.")]
[CharacteristicAttribute<MaySuspend>(true, "Delay establishes a durable timer.")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class Delay : StatefulActivity<ActivityUnit, bool, JsonElement?>
{
    /// <summary>The duration to suspend for, measured from the step that starts the wait.</summary>
    [ActivityInput(DefaultValue = "00:00:00", DefaultSyntax = "Literal")]
    public TimeSpan Duration { get; set; }

    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, JsonElement? start) =>
        ValueTask.FromResult(Duration < TimeSpan.Zero
            ? Fault("delay.duration.invalid", "Delay requires a nonnegative duration.")
            : Suspend(true, Wait.For(Duration)));

    protected override ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, bool state, JsonElement? payload) =>
        ValueTask.FromResult(Complete(ActivityUnit.Value));
}
