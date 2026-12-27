namespace Elsa.Activities;

/// <summary>What a host can run. The host registers it as a service; without one, an activity finds every capability.</summary>
public sealed record ActivityRuntimeCapabilities(bool Schedules = true, bool Timers = true, bool Children = true, bool RequestEndpoints = true);
