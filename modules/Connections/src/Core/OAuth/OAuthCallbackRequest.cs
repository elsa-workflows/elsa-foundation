namespace Elsa.Connections.Core.OAuth;

public sealed record OAuthCallbackRequest(string? Code, string? State, string? Error, string? ErrorDescription);
