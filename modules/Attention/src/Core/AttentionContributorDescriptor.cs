namespace Elsa.Attention.Core;

/// <param name="RequiredPermission">Guards everything the contributor reports, whichever way the caller asks.</param>
public sealed record AttentionContributorDescriptor(
    string Id,
    string DisplayName,
    string RequiredPermission,
    IReadOnlyCollection<AttentionThresholdDescriptor>? Thresholds = null);

public sealed record AttentionThresholdDescriptor(
    string Key,
    string DisplayName,
    string Description,
    string DefaultValue);
