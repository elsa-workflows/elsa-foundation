namespace Elsa.Activities.Runtime.Core.Models;

/// <summary>A named set of activity types the installed runtime cannot execute in this shell.</summary>
public sealed record RuntimeActivityExclusion(string SetName, IReadOnlyCollection<string> ActivityTypeKeys)
{
    /// <summary>Why the runtime cannot execute them, shown where an activity of the set is unavailable; null for none.</summary>
    public string? Reason { get; init; }
}
