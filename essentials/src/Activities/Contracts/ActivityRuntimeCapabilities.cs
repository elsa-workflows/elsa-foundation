namespace Elsa.Activities;

/// <summary>Runtime capabilities selected for an activity registration's availability check.</summary>
public readonly struct ActivityRuntimeCapabilities(bool schedules, bool timers, bool children, bool requestEndpoints)
{
    public bool Schedules { get; } = schedules;
    public bool Timers { get; } = timers;
    public bool Children { get; } = children;
    public bool RequestEndpoints { get; } = requestEndpoints;
}
