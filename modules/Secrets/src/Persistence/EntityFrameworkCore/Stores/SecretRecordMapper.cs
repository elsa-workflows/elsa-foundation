using System.Text.Json;
using Elsa.Secrets.Core;
using Elsa.Secrets.Persistence.EntityFrameworkCore.Entities;

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.Stores;

/// <summary>
/// Maps a secret to its row and back. The payload holds the whole secret; the other columns are derived from it for the
/// key, the list filters and the search.
/// </summary>
internal static class SecretRecordMapper
{
    public static SecretRecord ToRecord(Secret secret)
    {
        var record = new SecretRecord
        {
            TenantId = secret.TenantId,
            NormalizedName = NormalizedName(secret),
            Tombstone = Tombstone(secret),
            ConcurrencyToken = []
        };
        CopyTo(secret, record);
        return record;
    }

    /// <summary>Writes every column but the key.</summary>
    public static void CopyTo(Secret secret, SecretRecord record)
    {
        var activeVersions = secret.Versions
            .Where(version => version.Status == SecretStatus.Active)
            .ToArray();
        record.NameSearchKey = SecretsSearchKeys.SearchKey(secret.Name);
        record.DisplayNameSearchKey = SecretsSearchKeys.SearchKey(secret.DisplayName);
        record.TypeNameLookupKey = SecretsSearchKeys.LookupKey(secret.TypeName);
        record.StoreNameLookupKey = SecretsSearchKeys.LookupKey(secret.StoreName);
        record.ScopeLookupKey = secret.Scope is null ? null : SecretsSearchKeys.LookupKey(secret.Scope);
        record.Status = SecretsSearchKeys.StatusValue(secret.Status);
        record.HasNonExpiringActiveVersion = activeVersions.Any(version => version.ExpiresAt is null);
        record.MaxActiveVersionExpiresAt = activeVersions.Max(version => version.ExpiresAt?.ToUniversalTime());
        record.Payload = JsonSerializer.Serialize(secret, options: SecretsEfJson.Options);
        record.SchemaVersion = SecretsEfModule.SchemaVersion;
    }

    public static Secret Parse(string payload)
    {
        var secret = JsonSerializer.Deserialize<Secret>(payload, options: SecretsEfJson.Options)
            ?? throw new InvalidOperationException("Secret document content is invalid.");
        if (string.IsNullOrWhiteSpace(secret.Id))
            throw new JsonException("The stored secret has no identity.");

        return secret;
    }

    public static string NormalizedName(Secret secret) => secret.Name.ToLowerInvariant();

    /// <summary>
    /// The key part that tells this secret's row from the others under its name: empty while it holds the name, and its
    /// id once it is deleted.
    /// </summary>
    public static string Tombstone(Secret secret) => secret.Status == SecretStatus.Deleted ? secret.Id : "";
}
