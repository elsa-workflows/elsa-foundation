namespace Elsa.Connections.Core.OAuth;

public sealed record OAuthCallbackResponse(int StatusCode, string Status, string? Message);
