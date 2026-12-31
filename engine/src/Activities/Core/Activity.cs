using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Activities;

/// <summary>The common type of a registered leaf, composite or waiting implementation.</summary>
public interface IActivityImplementation;

/// <summary>An activity that runs once and returns a transition.</summary>
public interface IActivity : IActivityImplementation
{
    ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context);
}

/// <summary>The run and activation information available to an activity callback.</summary>
public sealed record ActivityExecutionContext(
    string RunId,
    string ActivityId,
    string IterationPath,
    int Attempt,
    string EffectKey,
    CancellationToken CancellationToken = default)
{
    /// <summary>
    /// How many earlier attempts of this <see cref="BackgroundAttribute">background activity</see> started and ended without a result,
    /// because their host was lost or gave the work back. Each of them may have had its outside effect, and a host that only froze may still have it.
    /// Always 0 for an activity that runs inline: it can run again after a crash without being told.
    /// </summary>
    public int LostAttempts { get; init; }
}

/// <summary>A leaf activity with a typed result.</summary>
public abstract class Activity<TResult> : IActivity
{
    protected abstract ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context);

    ValueTask<ActivityTransition> IActivity.ExecuteAsync(ActivityExecutionContext context) => ExecuteAsync(context);

    protected static ActivityTransition Complete(TResult result, string outcome = "Done") =>
        new(ActivityTransitionKind.Complete, ActivityValues.ToJson(result), outcome);

    protected static ActivityTransition Fault(string code, string message, string? category = null, string? faultType = null,
        bool isRetryable = false) =>
        new(ActivityTransitionKind.Fault, Fault: new ActivityFault(code, message, isRetryable, category, faultType));

    /// <summary>Ends the run Cancelled in this step's commit: the step's workflow state changes are discarded, no later
    /// step runs, and every wait of the run is withdrawn. To let the workflow route on, complete with a declared outcome.</summary>
    protected static ActivityTransition Cancel(string reason) =>
        new(ActivityTransitionKind.Cancel, Outcome: "Cancelled", Fault: new ActivityFault("cancelled", reason));
}

/// <summary>The JSON callback boundary used to run a waiting activity with its committed state.</summary>
public interface IStatefulActivity : IActivityImplementation
{
    int StateVersion { get; }
    ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, JsonElement? start);
    ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, JsonElement state, JsonElement? payload);
    ValueTask<ActivityTransition?> OnCancelled(ActivityExecutionContext context, JsonElement state);
    JsonElement MigrateState(int fromVersion, JsonElement state);
}

/// <summary>A waiting activity that serializes typed state across callbacks.</summary>
public abstract class StatefulActivity<TResult, TState, TEvent> : IStatefulActivity
{
    public virtual int StateVersion => 1;

    protected abstract ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context, TEvent? start);
    protected abstract ValueTask<ActivityTransition> ResumeAsync(ActivityExecutionContext context, TState state, TEvent? payload);

    protected virtual ValueTask<ActivityTransition?> OnCancelled(ActivityExecutionContext context, TState state) =>
        ValueTask.FromResult<ActivityTransition?>(null);

    public virtual JsonElement MigrateState(int fromVersion, JsonElement state) =>
        fromVersion == StateVersion ? state : throw new ActivityStateVersionException(fromVersion, StateVersion);

    ValueTask<ActivityTransition> IStatefulActivity.ExecuteAsync(ActivityExecutionContext context, JsonElement? start) =>
        ExecuteAsync(context, ActivityValues.FromJson<TEvent>(start));

    ValueTask<ActivityTransition> IStatefulActivity.ResumeAsync(ActivityExecutionContext context, JsonElement state, JsonElement? payload) =>
        ResumeAsync(context, ActivityValues.FromJson<TState>(state)!, ActivityValues.FromJson<TEvent>(payload));

    ValueTask<ActivityTransition?> IStatefulActivity.OnCancelled(ActivityExecutionContext context, JsonElement state) =>
        OnCancelled(context, ActivityValues.FromJson<TState>(state)!);

    protected static ActivityTransition Suspend(TState state, params Wait[] waits) =>
        waits.Length == 0
            ? throw new ArgumentException("A suspended activity needs at least one wait.", nameof(waits))
            : new(ActivityTransitionKind.Suspend, State: ActivityValues.ToJson(state), Waits: waits);

    protected static ActivityTransition Complete(TResult result, string outcome = "Done") =>
        new(ActivityTransitionKind.Complete, ActivityValues.ToJson(result), outcome);

    protected static ActivityTransition Fault(string code, string message) =>
        new(ActivityTransitionKind.Fault, Fault: new ActivityFault(code, message));
}

internal static class ActivityValues
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.Strict
    };

    internal static JsonElement ToJson<T>(T value) => JsonSerializer.SerializeToElement(value, Options);

    internal static T? FromJson<T>(JsonElement? value) =>
        value is { } json ? json.Deserialize<T>(Options) : default;
}
