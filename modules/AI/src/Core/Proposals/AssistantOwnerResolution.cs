namespace Elsa.AI.Core.Proposals;

/// <summary>Preview: an owner's recorded statement about an uncertain client operation (<see cref="AssistantActionProposal.OwnerResolution"/>).</summary>
public sealed record AssistantOwnerResolution(AssistantOwnerResolutionClaim Claim, string ActorId, DateTimeOffset ResolvedAt);

/// <summary>Preview: what the owner states about an uncertain client operation.</summary>
public enum AssistantOwnerResolutionClaim
{
    /// <summary>The owner states that the operation was applied.</summary>
    Applied,
    /// <summary>The owner states that the operation was not applied.</summary>
    NotApplied,
    /// <summary>The owner cannot tell whether the operation was applied.</summary>
    Unknown
}
