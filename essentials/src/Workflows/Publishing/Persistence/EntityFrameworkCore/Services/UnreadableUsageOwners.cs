namespace Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Services;

/// <summary>
/// The drafts and versions this host could not read and that have no rows in the usage view. Nothing in the view
/// leads back to them, so the next refresh has to be told to try them again. A restart reads everything again.
/// </summary>
internal sealed class UnreadableUsageOwners
{
    private volatile IReadOnlySet<(string Kind, string Id, string? TenantId)> keys = new HashSet<(string, string, string?)>();

    public bool Contains((string Kind, string Id, string? TenantId) key) => keys.Contains(key);

    public void Replace(IReadOnlySet<(string Kind, string Id, string? TenantId)> current) => keys = current;
}
