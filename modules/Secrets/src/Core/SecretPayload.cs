namespace Elsa.Secrets.Core;

public sealed class SecretPayload
{
    /// <summary>The metadata entry that names the configuration key the <c>configuration</c> store reads.</summary>
    public const string ConfigurationKeyMetadataName = "configurationKey";

    public string? Value { get; set; }
    public IDictionary<string, string> Metadata { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public static SecretPayload FromValue(string? value) => new() { Value = value };
}
