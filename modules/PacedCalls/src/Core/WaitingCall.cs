namespace Elsa.PacedCalls.Core;

/// <summary>A call that waits to be sent, without what it sends.</summary>
/// <param name="DueAt">When it may be sent, if the gate lets it through.</param>
/// <param name="Attempts">How often it was sent.</param>
/// <param name="MayHaveArrived">Whether an attempt got no answer, so the endpoint may have acted on it.</param>
/// <param name="Reason">Why the last attempt failed.</param>
public sealed record WaitingCall(string Id, string Endpoint, string RunId, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset DueAt,
    int Attempts, bool MayHaveArrived, string? Reason);

/// <summary>A place in the list of waiting calls, which stays valid when the call itself has gone.</summary>
public sealed record WaitingCallPosition(DateTimeOffset DueAt, string Id);
