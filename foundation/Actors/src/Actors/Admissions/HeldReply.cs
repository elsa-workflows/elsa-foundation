namespace Elsa.Actors.Admissions;

/// <summary>Where a caller waits for the answer to what it sent, and until when.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record HeldReply(string Address, long Deadline);
