namespace Elsa.Activities;

/// <summary>Declares a first-burst activity that performs no external effects, schedules no work and never waits.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class EffectFreeAttribute : Attribute;

/// <summary>Declares an activity whose only wait is a timer belonging to the current run.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class WaitsOnTimerOnlyAttribute : Attribute;

/// <summary>Declares that a leaf runs as background work after the turn that requested it commits.</summary>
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
}

/// <summary>Describes whether the activity may be replayed between committed turns.</summary>
public enum SideEffectProfile
{
    /// <summary>The default. A durable run commits the logical attempt before running an external effect.</summary>
    External,

    /// <summary>Replaying the activity from the same commit produces the same result and no external effect.</summary>
    ReplaySafe
}
