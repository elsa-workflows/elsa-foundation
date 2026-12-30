using Elsa.Actors.Core;

namespace Elsa.Actors.Admissions;

/// <summary>A workflow that ended.</summary>
/// <param name="Actor">The id under which its owner knows it.</param>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record EndedRoot(string Reference, long EndedAt, string Actor);

/// <summary>An ended workflow that nobody has work with, as it was at <paramref name="Revision"/>.</summary>
/// <param name="Content">Null when the store cannot read what it kept.</param>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record IdleRoot(string Actor, long Revision, (ActorHeader Header, string State)? Content);
