namespace Elsa.PacedCalls.Http;

/// <summary>An HTTP endpoint of this host.</summary>
/// <param name="ConnectTimeout">
/// How long finding the credentials may take, and opening the connection. It is shorter than the call may take, so that an endpoint
/// that doesn't respond at all is known to have received nothing.
/// </param>
internal sealed record PacedHttpEndpoint(string Name, PacedHttpSettings Settings, TimeSpan ConnectTimeout)
{
    public string ClientName => $"Elsa.PacedCalls.{Name}";
}
