namespace Elsa.Actors.Admissions;

/// <summary>A tenant's retention policy as stored. A window counts ticks, and null keeps the workflows that ended that way.</summary>
/// <param name="Authentication">What <see cref="RetentionPolicySeal"/> recognizes its own rows by.</param>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record StoredRetentionPolicy(string ActorType, long Revision, long? FinishedTicks, long? CancelledTicks, long? FaultedTicks,
    byte[] Authentication);
