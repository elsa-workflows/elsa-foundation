using System.Text.Json;
using Elsa.Primitives.Models;

namespace Elsa.Activities.Scheduling.Activities;

/// <summary>Suspends the run for a relative duration and completes when its durable timer fires.</summary>
[RefusesSecretBinding(nameof(Duration), SecretBindingRefusalReason.PersistedByActivity)]
[Activity("Elsa.Delay", Icon = "Hourglass")]
[ActivityOutcome("Done")]
[WaitsOnTimerOnly]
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
