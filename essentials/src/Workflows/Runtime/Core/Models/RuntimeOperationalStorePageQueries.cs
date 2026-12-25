namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>One finite, deterministic page of recurring schedules for one activation.</summary>
public sealed record RecurringTriggerScheduleActivationPageQuery : RuntimeStorePageRequest
{
    public RecurringTriggerScheduleActivationPageQuery(
        string activationId,
        int limit = DefaultLimit,
        string? continuationToken = null)
        : base(limit, continuationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activationId);
        ActivationId = activationId;
    }

    public string ActivationId { get; }
}

/// <summary>One finite, deterministic page of recurring schedules for one artifact.</summary>
public sealed record RecurringTriggerScheduleArtifactPageQuery : RuntimeStorePageRequest
{
    public RecurringTriggerScheduleArtifactPageQuery(
        string artifactId,
        int limit = DefaultLimit,
        string? continuationToken = null)
        : base(limit, continuationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactId);
        ArtifactId = artifactId;
    }

    public string ArtifactId { get; }
}
