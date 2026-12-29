namespace Elsa.Secrets.Core.Management;

public sealed class RotateSecretRequest
{
    public string? Value { get; set; }
    public string? ConfigurationKey { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public IDictionary<string, string> Metadata { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// When set, rotate only if the secret's current version still matches. A mismatch throws
    /// <c>SecretVersionConflictException</c>.
    /// </summary>
    public int? ExpectedVersion { get; set; }
}
