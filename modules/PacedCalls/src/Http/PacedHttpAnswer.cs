using System.Net;
using Elsa.PacedCalls.Core;

namespace Elsa.PacedCalls.Http;

/// <summary>What an HTTP endpoint answered.</summary>
/// <param name="Body">The text of the answer, or <c>null</c> when it was too large or not readable as text.</param>
public sealed record PacedHttpAnswer(HttpStatusCode Status, string? Body)
{
    /// <summary>
    /// The usual meaning of a status. A server error counts as unknown, because the endpoint may have acted on the call before it
    /// failed. Only a status that means "not now", or that asks for credentials, says that nothing happened.
    /// </summary>
    public CallResult ToResult()
    {
        var reason = $"The endpoint answered {(int)Status} {Status}.";
        return (int)Status switch
        {
            >= 200 and < 300 when Body is null => new(CallResultKind.Accepted, null, $"{reason} Its text was too large or not readable, so it was left out."),
            >= 200 and < 300 => CallResult.Accepted(Body),
            401 or 407 or 408 or 429 or 503 => CallResult.Unavailable(reason),
            >= 400 and < 500 => CallResult.Rejected(reason, Body),
            _ => CallResult.Unknown(reason)
        };
    }

    /// <summary>For logs, so without the text.</summary>
    public override string ToString() => $"{(int)Status} {Status}";
}
