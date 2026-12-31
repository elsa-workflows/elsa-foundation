using System.Text.RegularExpressions;

namespace Elsa.Attention.Core;

internal sealed partial class AttentionContributorCatalog
{
    private readonly SortedDictionary<string, IAttentionContributor> _contributors = new(StringComparer.OrdinalIgnoreCase);

    public AttentionContributorCatalog(IEnumerable<IAttentionContributor> contributors)
    {
        foreach (var contributor in contributors)
        {
            ValidateDescriptor(contributor.Descriptor);
            if (!_contributors.TryAdd(contributor.Descriptor.Id, contributor))
                throw new InvalidOperationException($"Attention contributor '{contributor.Descriptor.Id}' is already registered.");
        }
    }

    public IReadOnlyCollection<IAttentionContributor> All => _contributors.Values;

    public IReadOnlyCollection<IAttentionContributor> Select(IReadOnlyCollection<string> contributorIds)
    {
        if (contributorIds.Any(string.IsNullOrWhiteSpace))
            throw new AttentionQueryException("Contributor IDs cannot be empty.");

        var ids = contributorIds.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var unknown = ids.Where(id => !_contributors.ContainsKey(id)).ToArray();
        if (unknown.Length > 0)
            throw new AttentionQueryException($"Unknown attention contributor: {string.Join(", ", unknown)}.");

        return ids.Select(id => _contributors[id]).ToArray();
    }

    private static void ValidateDescriptor(AttentionContributorDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (!ContributorIdPattern().IsMatch(descriptor.Id))
            throw new ArgumentException("Contributor ID must contain only lower-case letters, digits, dots, and hyphens.", nameof(descriptor));
        if (string.IsNullOrWhiteSpace(descriptor.DisplayName))
            throw new ArgumentException("Contributor display name is required.", nameof(descriptor));
        if (string.IsNullOrWhiteSpace(descriptor.RequiredPermission))
            throw new ArgumentException("Contributor permission is required.", nameof(descriptor));

        var thresholds = descriptor.Thresholds ?? [];
        if (thresholds.Any(x => string.IsNullOrWhiteSpace(x.Key)
                                || string.IsNullOrWhiteSpace(x.DisplayName)
                                || string.IsNullOrWhiteSpace(x.Description)
                                || string.IsNullOrWhiteSpace(x.DefaultValue)))
            throw new ArgumentException("Attention threshold descriptors require a key, display name, description, and default value.", nameof(descriptor));
        if (thresholds.Select(x => x.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() != thresholds.Count)
            throw new ArgumentException("Attention threshold keys must be unique within a contributor.", nameof(descriptor));
    }

    [GeneratedRegex("^[a-z0-9]+(?:[.-][a-z0-9]+)*$")]
    private static partial Regex ContributorIdPattern();
}
