namespace Elsa.Attention.Core;

public sealed record AttentionItem(
    string Id,
    string Generation,
    AttentionSeverity Severity,
    string Title,
    string? Summary,
    DateTimeOffset OccurredAt,
    DateTimeOffset LastObservedAt,
    int Count,
    AttentionDestination Destination,
    IReadOnlyCollection<AttentionCorrelation> Correlations,
    AttentionSensitivity Sensitivity);

public sealed record AttentionDestination(string Path, string Label);

public sealed record AttentionCorrelation(string Kind, string Value);

public enum AttentionSeverity
{
    Critical,
    Warning,
    Info
}

public enum AttentionSensitivity
{
    Metadata,
    Restricted
}
