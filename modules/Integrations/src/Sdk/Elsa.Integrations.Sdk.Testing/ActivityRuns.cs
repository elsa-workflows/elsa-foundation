using System.Text.Json;
using Elsa.Activities;
using Elsa.Serialization.Core;

namespace Elsa.Integrations.Sdk.Testing;

/// <summary>Runs one connector activity the way the engine calls it, and reads what it returned.</summary>
public static class ActivityRuns
{
    /// <summary>Runs the activity once in a run of its own.</summary>
    /// <param name="lostAttempts">How many earlier attempts of a background activity were lost.</param>
    public static async Task<ActivityTransition> RunAsync(this IActivity activity, CancellationToken cancellationToken = default, int lostAttempts = 0)
    {
        ArgumentNullException.ThrowIfNull(activity);
        return await activity.ExecuteAsync(new ActivityExecutionContext("run-1", "activity-1", "", 1, "effect-1", cancellationToken) { LostAttempts = lostAttempts });
    }

    /// <summary>Runs the activity once and returns its result.</summary>
    /// <exception cref="InvalidOperationException">The activity did not complete.</exception>
    public static async Task<TResult> CompleteAsync<TResult>(this Activity<TResult> activity)
    {
        var transition = await activity.RunAsync();
        if (transition.Kind != ActivityTransitionKind.Complete)
            throw new InvalidOperationException($"The activity ended with {transition.Kind}: {transition.Fault?.Code} {transition.Fault?.Message}");
        return transition.Result!.Value.Deserialize<TResult>(JsonBaseline.Options)!;
    }

    /// <summary>Runs the activity once and returns its fault.</summary>
    /// <exception cref="InvalidOperationException">The activity did not fault.</exception>
    public static async Task<ActivityFault> FaultAsync(this IActivity activity) =>
        (await activity.RunAsync()).Fault ?? throw new InvalidOperationException("The activity did not fault.");
}
