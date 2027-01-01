using System.Text.Json.Serialization;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;

namespace Elsa.Secrets.Core;

public sealed class Secret
{
    public required string Id { get; init; }

    /// <summary>Creation identity of a managed credential's owner. Ordinary secrets have no owner.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OwnerId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PendingSecretWrite? PendingWrite { get; init; }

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

    /// <summary>Returns the highest active version still usable at the supplied instant.</summary>
    public SecretVersion? GetLatestActiveVersion(DateTimeOffset now) => Versions
        .Where(version => version.Status == SecretStatus.Active && !version.IsExpired(now))
        .MaxBy(version => version.Version);

    public SecretMetadata ToMetadata(DateTimeOffset now, string? revision = null)
    {
        var currentVersion = GetLatestActiveVersion(now);

        return new()
        {
            Id = Id,
            OwnerId = OwnerId,
            Revision = revision,
            TenantId = TenantId,
            Name = Name,
            DisplayName = DisplayName,
            Description = Description,
            TypeName = TypeName,
            StoreName = StoreName,
            Scope = Scope,
            Tags = Tags.ToArray(),
            Status = Status,
            CurrentVersion = currentVersion?.Version,
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt,
            ExpiresAt = currentVersion?.ExpiresAt
        };
    }

    /// <summary>Prepares the version after the latest one. It counts only once <see cref="AddVersion"/> adds it.</summary>
    public SecretVersion NextVersion(SecretPayload payload, DateTimeOffset? expiresAt, DateTimeOffset now) => new()
    {
        Version = Versions.Count == 0 ? 1 : Versions.Max(x => x.Version) + 1,
        CreatedAt = now,
        ExpiresAt = expiresAt,
        Payload = payload
    };

    /// <summary>
    /// Makes <paramref name="version"/> current and retires every other active version. A revoked secret is usable again
    /// with it, while its revoked versions stay revoked.
    /// </summary>
    public void AddVersion(SecretVersion version)
    {
        SetActiveVersions(SecretStatus.Retired);
        Versions.Add(version);
        Status = SecretStatus.Active;
    }

    public void Revoke()
    {
        SetActiveVersions(SecretStatus.Revoked);
        Status = SecretStatus.Revoked;
    }

    /// <summary>A copy that shares nothing changeable with this secret.</summary>
    public Secret Copy()
    {
        var copy = (Secret)MemberwiseClone();
        copy.Tags = new HashSet<string>(Tags, Tags.Comparer);
        copy.Versions = [.. Versions.Select(version => version.Copy())];
        return copy;
    }

    private void SetActiveVersions(SecretStatus status)
    {
        foreach (var version in Versions.Where(x => x.Status == SecretStatus.Active))
            version.Status = status;
    }
}

/// <summary>A single destination authorized alongside an expiring source, scoped to the owner's current revision.</summary>
public sealed record PendingSecretWrite(
    string TargetName,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TargetId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ExpectedVersion,
    int OwnerVersion)
{
    public override string ToString() => nameof(PendingSecretWrite);
}
