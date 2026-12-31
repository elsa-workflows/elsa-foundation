namespace Elsa.Attention.Core;

public sealed record AttentionContributorDescriptor(
    string Id,
    string DisplayName,
    string? RequiredPermission,
    IReadOnlyCollection<AttentionThresholdDescriptor>? Thresholds = null);

public sealed record AttentionThresholdDescriptor(
    string Key,
    string DisplayName,
    string Description,
    string DefaultValue);
