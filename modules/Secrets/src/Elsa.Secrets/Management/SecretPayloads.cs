using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;

namespace Elsa.Secrets.Management;

/// <summary>What creating and rotating a secret share: the payload shape and the type/store check.</summary>
internal static class SecretPayloads
{
    public static SecretPayload Create(string? value, string? configurationKey, IDictionary<string, string> metadata)
    {
        if (metadata is null)
            throw new InvalidSecretException("Secret metadata cannot be null.");

        var payload = new SecretPayload
        {
            Value = value,
            Metadata = new Dictionary<string, string>(metadata, StringComparer.OrdinalIgnoreCase)
        };

        if (!string.IsNullOrWhiteSpace(configurationKey))
            payload.Metadata[SecretPayload.ConfigurationKeyMetadataName] = configurationKey.Trim();

        return payload;
    }

    public static void EnsureSupports(this ISecretTypeProvider typeProvider, string storeName)
    {
        if (!typeProvider.Descriptor.SupportedStoreNames.Contains(storeName, StringComparer.OrdinalIgnoreCase))
            throw new SecretStoreConfigurationException("Secret type is not compatible with the selected store.");
    }
}
