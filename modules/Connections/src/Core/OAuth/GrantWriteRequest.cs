namespace Elsa.Connections.Core.OAuth;

public sealed class GrantWriteRequest
{
    public required string TenantId { get; init; }
    public required string ConnectionName { get; init; }
    public required string GrantSecretName { get; init; }
    public required int ExpectedSecretVersion { get; init; }
    public required string AccessToken { get; init; }
    public string? RefreshToken { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }
    public string? TokenType { get; init; }
    public string? Scope { get; init; }
}
