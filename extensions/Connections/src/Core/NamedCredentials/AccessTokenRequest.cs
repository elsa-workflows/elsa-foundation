namespace Elsa.Connections.Core.NamedCredentials;

public sealed record AccessTokenRequest(string Name, string? Audience = null, IReadOnlyDictionary<string, string>? Properties = null);
