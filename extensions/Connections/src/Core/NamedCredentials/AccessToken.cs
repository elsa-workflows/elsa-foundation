namespace Elsa.Connections.Core.NamedCredentials;

public sealed record AccessToken(string TokenType, string Token, DateTimeOffset ExpiresOn)
{
    public override string ToString() => SensitiveValue.Redacted;
}
