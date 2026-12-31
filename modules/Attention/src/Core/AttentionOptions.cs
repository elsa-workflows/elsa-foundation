namespace Elsa.Attention.Core;

public sealed class AttentionOptions
{
    public TimeSpan ContributorTimeout { get; set; } = TimeSpan.FromSeconds(5);

    public int MaxItemsPerContributor { get; set; } = 5;

    public int MaxDownstreamCallsPerContributor { get; set; } = 2;

    public bool ExposeRestrictedSummaries { get; set; }

    public Dictionary<string, Dictionary<string, string>> ContributorThresholdOverrides { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}
