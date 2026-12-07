using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>
/// The single content-addressed artifact store. Artifacts are immutable and one row per distinct
/// behavior; scope, expiry and deletion are reference facts (see <see cref="IWorkflowExecutableSourceReferenceStore"/>),
/// so this store keeps only the minimal artifact surface. Saving is idempotent by <c>ArtifactId</c>.
/// </summary>
public interface IWorkflowExecutableStore
{
    /// <summary>Whether this selected store preserves typed model material alongside native artifacts.</summary>
    /// <remarks>Admission must additionally qualify the complete selected reference, closure, lease and retention path.
    /// A legacy provider or decorator refuses by default; forwarding only the native boundary is insufficient.</remarks>
    bool SupportsModelMaterial => false;

    /// <summary>Reads exact native/model material and its physical incarnation without inventing a native root.</summary>
    /// <remarks>Providers retain infrastructure failures as contextual domain persistence exceptions with their original cause.
    /// Caller-requested cancellation propagates with the caller's token.</remarks>
    ValueTask<RuntimeExecutionMaterial?> FindMaterialAsync(string artifactId, CancellationToken cancellationToken = default) =>
        cancellationToken.IsCancellationRequested ? ValueTask.FromCanceled<RuntimeExecutionMaterial?>(cancellationToken) :
            ValueTask.FromException<RuntimeExecutionMaterial?>(new NotSupportedException($"{GetType().Name} does not support runtime model material."));

    /// <summary>Reads one exact native/model source after stored-type/UTF8 byte preflight in a consistent snapshot.</summary>
    /// <remarks>The actual selected provider must match expectedScope, refuse unknown wire shapes and bound decoding
    /// before loading payloads. Legacy providers/decorators refuse; forwarding an ordinary read is insufficient.</remarks>
    ValueTask<RuntimeMaterialSourceSnapshot?> FindMaterialBoundedAsync(string artifactId, PersistenceScope expectedScope,
        RuntimeSourceReadLimits limits, CancellationToken cancellationToken = default) =>
        ValueTask.FromException<RuntimeMaterialSourceSnapshot?>(new RuntimeSourceReadException("runtime_source_material_profile_unsupported", true));

    /// <summary>Saves immutable versioned model material through this artifact provider's coordination boundary.</summary>
    /// <remarks>Providers retain infrastructure failures as contextual domain persistence exceptions with their original cause.
    /// Caller-requested cancellation propagates with the caller's token.</remarks>
    ValueTask SaveModelAsync(RuntimeModelMaterial material, CancellationToken cancellationToken = default) =>
        cancellationToken.IsCancellationRequested ? ValueTask.FromCanceled(cancellationToken) :
            ValueTask.FromException(new NotSupportedException($"{GetType().Name} does not support runtime model material."));

    /// <summary>Pages both material kinds so retention cannot silently overlook a model artifact.</summary>
    /// <remarks>Providers retain infrastructure failures as contextual domain persistence exceptions with their original cause.
    /// Caller-requested cancellation propagates with the caller's token.</remarks>
    ValueTask<RuntimeStorePage<RuntimeExecutionMaterial>> ListMaterialPageAsync(RuntimeStorePageRequest request, CancellationToken cancellationToken = default) =>
        cancellationToken.IsCancellationRequested ? ValueTask.FromCanceled<RuntimeStorePage<RuntimeExecutionMaterial>>(cancellationToken) :
            ValueTask.FromException<RuntimeStorePage<RuntimeExecutionMaterial>>(new NotSupportedException($"{GetType().Name} does not support runtime model material paging."));

    /// <summary>The physical material/lease boundary used for provider coordination.</summary>
    /// <remarks>Returns this store unless an explicitly cooperating decorator forwards every material mutation,
    /// lease and deletion-guard operation unchanged to another boundary. Resolving it performs no I/O. Normal reads and writes must still use
    /// the selected store, preserving cache invalidation and other decorator behavior. This is not independent authority.</remarks>
    IWorkflowExecutableStore GetMaterialStore() => this;

    /// <summary>Lists backend-owned executable roots that must be retained by a guarded collector.</summary>
    ValueTask<IReadOnlyCollection<string>> ListMaterialRetentionRootIdsAsync(CancellationToken cancellationToken = default)
    {
        var material = GetMaterialStore();
        return ReferenceEquals(this, material)
            ? ValueTask.FromResult<IReadOnlyCollection<string>>([])
            : material.ListMaterialRetentionRootIdsAsync(cancellationToken);
    }

    /// <summary>Saves the artifact. Idempotent by <c>ArtifactId</c>: an existing artifact is left untouched.</summary>
    ValueTask SaveAsync(WorkflowExecutable executable, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves one closure's immutable artifacts as a single atomic unit. Either every previously absent artifact
    /// becomes visible together or none does; already-present content-addressed artifacts are left untouched.
    /// </summary>
    /// <remarks>
    /// Reconciliation requires this stronger boundary because a closure is its isolation unit. Custom stores that
    /// do not support atomic multi-artifact writes fail closed instead of silently degrading to sequential saves.
    /// </remarks>
    ValueTask SaveBatchAsync(
        IReadOnlyList<WorkflowExecutable> executables,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromException(new NotSupportedException(
            $"{GetType().Name} does not support atomic workflow executable batches."));

    /// <summary>
    /// Unconditionally deletes an artifact for exceptional privileged administration and low-level store tests.
    /// Garbage collection must use the guarded overload.
    /// </summary>
    ValueTask<bool> DeleteAsync(string artifactId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Attempts to acquire a provider-backed lease before establishing a new durable retention root.
    /// Returns <see langword="null"/> while an unexpired deletion guard owns the artifact.
    /// </summary>
    ValueTask<WorkflowExecutableRootWriteLease?> TryAcquireRootWriteLeaseAsync(
        string artifactId,
        string leaseId,
        DateTimeOffset expiresAt,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>Renews a matching, unexpired root-write lease.</summary>
    ValueTask<bool> RenewRootWriteLeaseAsync(
        WorkflowExecutableRootWriteLease lease,
        DateTimeOffset expiresAt,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>Releases a matching root-write lease. Stale and already-released leases are ignored.</summary>
    ValueTask ReleaseRootWriteLeaseAsync(
        WorkflowExecutableRootWriteLease lease,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Attempts to reserve an artifact for deletion. Returns <see langword="null"/> while any unexpired root-write
    /// lease exists or another deletion operation owns the guard.
    /// </summary>
    ValueTask<WorkflowExecutableDeletionGuard?> TryBeginDeletionAsync(
        string artifactId,
        string operationId,
        DateTimeOffset expiresAt,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>Cancels a matching deletion guard so root writers may proceed.</summary>
    ValueTask<bool> CancelDeletionAsync(
        WorkflowExecutableDeletionGuard guard,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes only when the supplied deletion guard is current and unexpired and no root-write lease is live.
    /// </summary>
    ValueTask<bool> DeleteAsync(
        WorkflowExecutableDeletionGuard guard,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>Finds an artifact by id, or null.</summary>
    ValueTask<WorkflowExecutable?> FindAsync(string artifactId, CancellationToken cancellationToken = default);

    /// <summary>Reads one finite, forward-only page of stored artifacts.</summary>
    ValueTask<RuntimeStorePage<WorkflowExecutable>> ListPageAsync(
        RuntimeStorePageRequest request,
        CancellationToken cancellationToken = default);
}
