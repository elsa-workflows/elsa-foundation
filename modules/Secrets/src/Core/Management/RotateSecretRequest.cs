namespace Elsa.Secrets.Core.Management;

public sealed class RotateSecretRequest
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ExpectedOwnerId { get; internal init; }
    /// <summary>When present, the stored secret must have this creation identity even when the version matches.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ExpectedSecretId { get; internal init; }
    /// <summary>For a managed replacement, match the record read before saving its owner, even if its value has expired.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ExpectedRevision { get; internal init; }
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
