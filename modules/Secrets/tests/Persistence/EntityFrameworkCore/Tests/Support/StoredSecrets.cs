using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Elsa.Secrets.Tests.Support;

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.Tests.Support;

internal static class StoredSecrets
{
    public static Secret Secret(
        string tenantId,
        string name,
        string value,
        string? displayName = null,
        string storeName = SecretStoreNames.Encrypted,
        string? scope = null,
        DateTimeOffset? expiresAt = null) => new()
        {
            Id = SecretTestIds.Next(),
            TenantId = tenantId,
            Name = name,
            DisplayName = displayName ?? name,
            TypeName = SecretTypeNames.Text,
            StoreName = storeName,
            Scope = scope,
            Versions =
            [
                new SecretVersion
                {
                    Version = 1,
                    ExpiresAt = expiresAt,
                    Payload = SecretPayload.FromValue(value)
                }
            ]
        };
}
