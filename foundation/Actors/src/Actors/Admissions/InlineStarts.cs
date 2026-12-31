using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Admissions;

/// <summary>
/// Protects the executables of inline starts whose first turn already ran, and commits their checkpoints on the
/// protector's own transaction. The protector calls <paramref name="write"/> with that transaction and asks
/// <paramref name="canCommit"/> just before it commits. False means nothing was committed.
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public delegate ValueTask<bool> ProtectInlineCommitAsync(IReadOnlyList<PendingRootStart> starts,
    Func<SharedStoreTransaction, CancellationToken, ValueTask<bool>> write, Func<bool> canCommit, CancellationToken token);

/// <summary>The owner's observed outcome for a qualified inline root start.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public enum InlineStartDisposition { Volatile, Committed, Refused, Unavailable, Unknown }

/// <summary>A qualified inline start receipt. Only a committed start includes an actor reference.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public readonly record struct InlineStartOutcome(InlineStartDisposition Disposition,
    ActorCore.ActorRef? Actor = null, ActorCore.ActorStatus? Status = null)
{
    /// <summary>The admission limit that refused this start, when applicable.</summary>
    public ActorCore.RefusalReason? RefusalReason { get; init; }

    /// <summary>The retry interval for a start that could not enter the owner's queue.</summary>
    public TimeSpan? RetryAfter { get; init; }
}

/// <summary>An isolated inline start and its independently bounded live response observation.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public readonly record struct InlineHeldStartOutcome(InlineStartOutcome Start, ActorCore.Reply? Reply);
