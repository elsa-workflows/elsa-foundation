namespace Elsa.Weaver.Core.Proposals;

/// <summary>Preview: an owner's recorded statement about an uncertain client operation (<see cref="WeaverActionProposal.OwnerResolution"/>).</summary>
public sealed record WeaverOwnerResolution(WeaverOwnerResolutionClaim Claim, string ActorId, DateTimeOffset ResolvedAt);

/// <summary>Preview: what the owner states about an uncertain client operation.</summary>
public enum WeaverOwnerResolutionClaim
{
    /// <summary>The owner states that the operation was applied.</summary>
    Applied,
    /// <summary>The owner states that the operation was not applied.</summary>
    NotApplied,
    /// <summary>The owner cannot tell whether the operation was applied.</summary>
    Unknown
}
