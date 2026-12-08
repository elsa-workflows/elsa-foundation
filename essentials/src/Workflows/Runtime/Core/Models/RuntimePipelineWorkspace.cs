using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// Mutable per-dispatch workspace carried alongside the (immutable) pipeline context. Move 2 relocates a handler's
/// inline phases into their named slots; the handler runs in the <c>Invoke</c> slot and stages phase results here for
/// later slot middleware to apply. The context record stays immutable — only this workspace mutates.
/// </summary>
public sealed class RuntimePipelineWorkspace
{
    /// <summary>
    /// The invocation of the work item's selected handler, staged by the dispatcher for the <c>Invoke</c>-slot
    /// middleware to run in the before-<c>next</c> direction (so the handler executes before <c>Checkpoint</c>). The
    /// <c>Invoke</c> middleware clears this once it has run the handler; a non-null value surviving to the pipeline
    /// terminal means the <c>Invoke</c> slot was missing from the plan and is a hard error. Null when the handler runs
    /// as the pipeline terminal instead (e.g. the activity pipeline, not yet decomposed).
    /// </summary>
    public Func<IRuntimePipelineContext, ValueTask>? InvokeHandler { get; set; }

    /// <summary>
    /// The workflow-scoped service provider the drain established for this dispatch (the drain request's ambient
    /// services), staged explicitly by the dispatcher so slot-invoked handlers read it from the workspace instead of an
    /// AsyncLocal service locator. Null when the drain carried no ambient services, in which case a handler that
    /// needs a scope creates its own — byte-identical to the former <c>accessor.Current is null</c> fallback. Distinct
    /// from the coalescing layer's opt-in ambient <em>session flag</em>, which remains a deliberate documented exception.
    /// </summary>
    public IServiceProvider? AmbientServices { get; set; }

    /// <summary>
    /// The partition this dispatch's work item belongs to, staged by the dispatcher from the persistence scope its own
    /// DI scope is bound to (the command's partition). A handler that creates its own scope because the drain carried
    /// no <see cref="AmbientServices"/> binds that scope to this partition; a scope created without it would carry the
    /// host's persistence scope instead. Null when the dispatching scope is bound to no single partition.
    /// </summary>
    public PersistenceScope? PersistenceScope { get; set; }

    /// <summary>
    /// The dispatch's cancellation token, staged so slot middleware (the pipeline delegate threads no token) can forward
    /// it to cancellable work such as the checkpoint commit.
    /// </summary>
    public CancellationToken CancellationToken { get; set; }

    private readonly List<RuntimeCheckpointCommit> _pendingCheckpointCommits = [];

    /// <summary>
    /// The ordered checkpoint commits a handler assembled in the <c>Invoke</c> slot for the <c>Checkpoint</c> slot to
    /// persist. The Checkpoint middleware drains this list <em>in stage order</em>, calling
    /// <c>RuntimeCheckpointCommitter.CommitAsync</c> once per entry — one staged entry maps to exactly one committer
    /// call, byte-identical to the handler's former inline sequence. Most handlers stage exactly one commit; handlers
    /// that commit multiple times per dispatch (e.g. InvokeActivity) stage several. The Checkpoint slot MUST NOT fold or
    /// batch these into a single commit: folding adjacent commits is the coalescing layer's job, and batching at the
    /// slot would change coalescing-boundary detection and single-writer fencing granularity.
    /// </summary>
    public IReadOnlyList<RuntimeCheckpointCommit> PendingCheckpointCommits => _pendingCheckpointCommits;

    /// <summary>Appends a checkpoint commit to the ordered staged list, preserving stage order for the Checkpoint slot.</summary>
    public void StageCheckpointCommit(RuntimeCheckpointCommit commit)
    {
        ArgumentNullException.ThrowIfNull(commit);
        _pendingCheckpointCommits.Add(commit);
    }

    /// <summary>
    /// Convenience for the single-commit handlers (Cancel, Checkpoint): getting returns the sole staged commit (or null);
    /// setting clears the staged list and stages the given commit (or clears it when set to null). Handlers that stage
    /// more than one commit per dispatch use <see cref="StageCheckpointCommit"/> and <see cref="PendingCheckpointCommits"/>
    /// directly. Backed by the same ordered list the Checkpoint slot drains, so both paths persist identically.
    /// </summary>
    public RuntimeCheckpointCommit? PendingCheckpointCommit
    {
        get => _pendingCheckpointCommits.Count == 0 ? null : _pendingCheckpointCommits[^1];
        set
        {
            _pendingCheckpointCommits.Clear();
            if (value is not null)
                _pendingCheckpointCommits.Add(value);
        }
    }
}
