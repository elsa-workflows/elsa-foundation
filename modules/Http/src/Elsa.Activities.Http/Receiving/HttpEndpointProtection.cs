namespace Elsa.Activities.Http.Receiving;

/// <summary>Who may call a protected endpoint: every signed-in caller, or those a named authorization policy permits.</summary>
internal sealed record HttpEndpointProtection(string? Policy)
{
    /// <summary>The protection an author asked for, or null for an endpoint that anyone may call. A policy protects on its own.</summary>
    internal static HttpEndpointProtection? Of(bool authorize, string? policy) =>
        !string.IsNullOrWhiteSpace(policy) ? new(policy) : authorize ? new((string?)null) : null;
}
