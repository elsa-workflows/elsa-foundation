namespace Elsa.Actors.Admissions;

/// <summary>A running workflow that waits for an event.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record EventWait(string Actor, string Wait, int Partition, string Reference);

/// <summary>A wait that has yet to look at events that were there before it.</summary>
/// <param name="Registration">Tells this wait from a later one with the same name.</param>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record WaitBehind(string Key, string Actor, string Wait, string Registration);

/// <summary>The events that a wait has yet to look at: those after <paramref name="After"/> up to <paramref name="Through"/>.</summary>
/// <param name="RetainFrom">Until when an event must be kept at least for this wait to get it.</param>
/// <param name="Receiver">The wait, or null when its workflow does not run anymore.</param>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record UnseenEvents(string Tenant, string Key, long After, long Through, long RetainFrom, EventWait? Receiver);
