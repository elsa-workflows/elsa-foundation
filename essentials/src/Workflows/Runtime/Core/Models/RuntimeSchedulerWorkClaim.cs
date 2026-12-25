namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// A fenced scheduler-work claim. Both the monotonically increasing token and provider revision must
/// match when the claimant renews, releases, or completes the claim.
/// </summary>
public sealed class RuntimeSchedulerWorkClaim
{
    public RuntimeSchedulerWorkClaim(
        RuntimeSchedulerWorkItem item,
        string ownerId,
        long fencingToken,
        long revision,
        DateTimeOffset claimedAt,
        DateTimeOffset visibleAfter)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        if (fencingToken <= 0)
            throw new ArgumentOutOfRangeException(nameof(fencingToken), "Scheduler work claim fencing token must be positive.");
        if (revision <= 0)
            throw new ArgumentOutOfRangeException(nameof(revision), "Scheduler work claim revision must be positive.");
        if (visibleAfter <= claimedAt)
            throw new ArgumentOutOfRangeException(nameof(visibleAfter), "Scheduler work visibility deadline must follow the claim time.");

        Item = item;
        OwnerId = ownerId;
        FencingToken = fencingToken;
        Revision = revision;
        ClaimedAt = claimedAt;
        VisibleAfter = visibleAfter;
    }

    public RuntimeSchedulerWorkItem Item { get; }
    public string OwnerId { get; }
    public long FencingToken { get; }
    public long Revision { get; }
    public DateTimeOffset ClaimedAt { get; }
    public DateTimeOffset VisibleAfter { get; }
}
