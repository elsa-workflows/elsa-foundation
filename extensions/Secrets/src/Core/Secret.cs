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
}
