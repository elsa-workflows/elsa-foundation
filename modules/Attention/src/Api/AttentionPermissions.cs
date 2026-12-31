using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Attention.Api;

internal static class AttentionPermissions
{
    public const string Read = "attention:read";
}

internal sealed class AttentionPermissionContributor : IPermissionContributor
{
    public string OwnerId => AttentionApi.OwnerId;

    public IEnumerable<Permission> Contribute() =>
    [
        new(AttentionPermissions.Read, "Read attention items", "Attention", "Read aggregated attention items for the authenticated tenant.")
    ];
}
