namespace Elsa.Activities;

/// <summary>Declares a first-burst activity that performs no external effects, schedules no work and never waits.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class EffectFreeAttribute : Attribute;

/// <summary>Declares an activity whose only wait is a timer belonging to the current run.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class WaitsOnTimerOnlyAttribute : Attribute;

/// <summary>Declares that a leaf runs as background work after the turn that requested it commits.</summary>
/// <remarks>
/// The author promises two things that no code can check (ADR 0093, C7 and C8). The activity stops when its cancellation token is
/// cancelled. And it tolerates running again after its host is lost: its outside effect is idempotent, or carries
/// <see cref="ActivityExecutionContext.EffectKey"/>, or its documentation says that the effect can happen twice.
/// <see cref="ActivityExecutionContext.LostAttempts"/> tells it when that may have happened.
/// </remarks>
[AttributeUsage(AttributeTargets.Class)]
public sealed class BackgroundAttribute : Attribute
{
    /// <summary>
    /// The input that may override the time limit: its contract key, or the name of the property that declares it
    /// (for example <c>nameof(Timeout)</c>), which is read as that input's key.
    /// </summary>
    public string? TimeoutInput { get; init; }

    /// <summary>The time limit in milliseconds when the input is unbound or nonpositive, or zero for no limit. It counts from the moment a host starts the activity.</summary>
    public long DefaultTimeoutMilliseconds { get; init; }

    /// <summary>The outcome selected when the time limit passes; without one, the activity faults.</summary>
    public string? TimeoutOutcome { get; init; }

    /// <summary>
    /// How often the activity runs at most when it reports a fault with <see cref="ActivityFault.IsRetryable"/>. One, the default, never
    /// runs it again. A host can change the number, but it cannot turn retries on for an activity that leaves them off.
    /// </summary>
    public int MaxAttempts { get; init; } = 1;

    /// <summary>The milliseconds before the second attempt. The wait doubles with every further attempt.</summary>
    public int FirstRetryDelayMilliseconds { get; init; } = BackgroundPlacement.DefaultFirstRetryDelayMilliseconds;
}

/// <summary>Describes whether the activity may be replayed between committed turns.</summary>
public enum SideEffectProfile
{
    /// <summary>The default. A durable run commits the logical attempt before running an external effect.</summary>
    External,

    /// <summary>Replaying the activity from the same commit produces the same result and no external effect.</summary>
    ReplaySafe
}
