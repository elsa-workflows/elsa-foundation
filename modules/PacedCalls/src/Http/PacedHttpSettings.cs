using Elsa.PacedCalls.Core;

namespace Elsa.PacedCalls.Http;

/// <summary>Where the calls to an HTTP endpoint go, and what its answers mean.</summary>
public sealed record PacedHttpSettings
{
    /// <summary>
    /// The address that every call starts with, such as <c>https://api.example.com/v1/</c>. It ends with a slash. A workflow only
    /// adds a path, so it can't send a call, or the credentials of <see cref="Connection"/>, anywhere else.
    /// </summary>
    public required Uri BaseAddress { get; init; }

    /// <summary>The HTTP Connection that holds the credentials. This needs the <c>HttpConnections</c> feature. OAuth2 doesn't work here.</summary>
    public string? Connection { get; init; }

    /// <summary>
    /// The header with <see cref="PacedCall.Id"/>. Turn <see cref="PacedEndpoint.RecognizesRepeats"/> on only when the endpoint
    /// uses it to ignore a call that it has seen.
    /// </summary>
    public string IdHeader { get; init; } = "Idempotency-Key";

    /// <summary>
    /// The path of a harmless GET request that succeeds only when the endpoint can take calls. A closed gate is then tested with it
    /// instead of with a waiting call.
    /// </summary>
    public string? HealthCheckPath { get; init; }

    /// <summary>What an answer means for the call. Replace it when the endpoint uses status codes in its own way.</summary>
    public Func<PacedHttpAnswer, CallResult> Interpret { get; init; } = answer => answer.ToResult();
}
