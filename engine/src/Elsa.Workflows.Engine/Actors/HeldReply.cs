namespace Elsa.Workflows.Engine.Actors;

/// <summary>Where a caller waits for the answer to what it sent, and until when.</summary>
internal sealed record HeldReply(string Address, long Deadline);
