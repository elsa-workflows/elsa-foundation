namespace Elsa.Secrets.Core.Persistence;

/// <summary>A snapshot of the names to include or exclude before counting and paging a tenant's records.</summary>
public sealed class SecretNameFilter
{
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);

    private SecretNameFilter(IReadOnlyCollection<string> names, bool exclude)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (names.Count > SecretRecordStoreListRequest.MaximumFacetValues)
            throw new ArgumentOutOfRangeException(nameof(names), "The secret name filter is too large.");

        foreach (var name in names)
        {
            SecretNameConstraints.Validate(name);
            _names.Add(name.ToLowerInvariant());
        }

        NormalizedNames = Array.AsReadOnly(_names.ToArray());
        Exclude = exclude;
    }

    public IReadOnlyList<string> NormalizedNames { get; }
    public bool Exclude { get; }

    /// <summary>Matches a stored name using the case-insensitive identity of Secrets.</summary>
    public bool Matches(string name) => _names.Contains(name) != Exclude;

    /// <summary>No restriction beyond the tenant and other query filters.</summary>
    public static SecretNameFilter All { get; } = Except([]);

    /// <summary>An empty selection matches nothing.</summary>
    public static SecretNameFilter Only(IReadOnlyCollection<string> names) => new(names, exclude: false);

    public static SecretNameFilter Except(IReadOnlyCollection<string> names) => new(names, exclude: true);
}
