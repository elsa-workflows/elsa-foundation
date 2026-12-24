using Elsa.Primitives.Identity;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;

namespace Elsa.Secrets.Core;

public sealed class Secret
{
    public string Id { get; set; } = ShortIdentityGenerator.Generate(DateTimeOffset.UtcNow);
    public string TenantId { get; set; } = "";
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? Description { get; set; }
    public string TypeName { get; set; } = SecretTypeNames.Text;
    public string StoreName { get; set; } = SecretStoreNames.Encrypted;
    public string? Scope { get; set; }
    public HashSet<string> Tags { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public SecretStatus Status { get; set; } = SecretStatus.Active;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UnixEpoch;
    public DateTimeOffset? UpdatedAt { get; set; }
    public IList<SecretVersion> Versions { get; set; } = [];

    public SecretVersion? LatestActiveVersion => Versions
        .Where(x => x.Status == SecretStatus.Active && !x.IsExpired())
        .OrderByDescending(x => x.Version)
        .FirstOrDefault();

    /// <summary>Retires every active version and makes a new one current.</summary>
    public SecretVersion AddVersion(SecretPayload payload, DateTimeOffset? expiresAt, DateTimeOffset now)
    {
        SetActiveVersions(SecretStatus.Retired);
        var version = new SecretVersion
        {
            Version = Versions.Count == 0 ? 1 : Versions.Max(x => x.Version) + 1,
            CreatedAt = now,
            ExpiresAt = expiresAt,
            Payload = payload
        };
        Versions.Add(version);
        Status = SecretStatus.Active;
        return version;
    }

    public void Revoke()
    {
        SetActiveVersions(SecretStatus.Revoked);
        Status = SecretStatus.Revoked;
    }

    private void SetActiveVersions(SecretStatus status)
    {
        foreach (var version in Versions.Where(x => x.Status == SecretStatus.Active))
            version.Status = status;
    }
}
