namespace Elsa.Activities.Design.Core.Options;

public sealed class ActivityAvailabilityOptions
{
    public const string SectionName = "Elsa:Activities:Availability";

    public IDictionary<string, string[]> Sets { get; set; } = new Dictionary<string, string[]>(StringComparer.Ordinal);

    public ActivityAvailabilityRuleSet Include { get; set; } = new();

    public ActivityAvailabilityRuleSet Exclude { get; set; } = new();

    /// <summary>Why a set's activities are unavailable, by set name, where a host excludes the set and says why.</summary>
    public IDictionary<string, string> SetReasons { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// The reason of the first excluded set, by name, that holds <paramref name="activityTypeKey"/> and has one in
    /// <see cref="SetReasons"/>; null when no such set holds it.
    /// </summary>
    public string? ExclusionReason(string activityTypeKey) => Exclude.Sets
        .Order(StringComparer.Ordinal)
        .Where(set => SetReasons.ContainsKey(set) && Sets.TryGetValue(set, out var keys) && keys.Contains(activityTypeKey, StringComparer.Ordinal))
        .Select(set => SetReasons[set])
        .FirstOrDefault();
}
