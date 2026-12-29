using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Services.Executables;

public sealed partial class InMemoryWorkflowExecutableSourceReferenceStore : IWorkflowExecutableSourceReferenceStore
{
    private readonly Dictionary<string, WorkflowExecutableSourceReference> _references = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    private readonly InMemoryWorkflowExecutableStore? _executableStore;
    private readonly TimeProvider _clock = TimeProvider.System;
    internal InMemoryWorkflowExecutableStore? FencedArtifactStore => _executableStore;
    public InMemoryWorkflowExecutableSourceReferenceStore() { }
    public InMemoryWorkflowExecutableSourceReferenceStore(IWorkflowExecutableStore executableStore) : this(executableStore, TimeProvider.System) { }
    public InMemoryWorkflowExecutableSourceReferenceStore(IWorkflowExecutableStore executableStore, TimeProvider? clock)
    {
        _executableStore = executableStore?.GetMaterialStore() as InMemoryWorkflowExecutableStore;
        _clock = clock ?? TimeProvider.System;
    }

    public ValueTask<bool> TryDeleteDoomedAsync(WorkflowExecutableSourceReference expectedDoomedReference,
        DateTimeOffset now, WorkflowExecutableDeletionGuard deletionGuard, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedDoomedReference); ArgumentNullException.ThrowIfNull(deletionGuard);
        cancellationToken.ThrowIfCancellationRequested();
        if (expectedDoomedReference.ArtifactId != deletionGuard.ArtifactId)
            throw new ArgumentException("The reference and deletion guard differ.", nameof(deletionGuard));
        if (_executableStore is null) throw new NotSupportedException("The source store requires its native artifact store for guarded deletion.");
        return ValueTask.FromResult(_executableStore.ExecuteUnderDeletionGuard(deletionGuard, now, () =>
            TryDeleteDoomedAsync(expectedDoomedReference, now, cancellationToken).GetAwaiter().GetResult()));
    }

    public ValueTask SaveAsync(WorkflowExecutableSourceReference reference, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentException.ThrowIfNullOrWhiteSpace(reference.SourceReferenceId);
        if (reference.PublicationScope is not null) throw new NotSupportedException("Generic source saves cannot assert protected logical publication scope.");

        lock (_gate)
            _references[reference.SourceReferenceId] = reference;

        return ValueTask.CompletedTask;
    }

    internal T ExecuteUnderReferenceGate<T>(Func<IReadOnlyDictionary<string, WorkflowExecutableSourceReference>, T> operation)
    {
        lock (_gate)
            return operation(_references);
    }

    public ValueTask<WorkflowExecutableSourceReference?> FindAsync(string sourceReferenceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceReferenceId);

        lock (_gate)
            return ValueTask.FromResult(_references.GetValueOrDefault(sourceReferenceId));
    }

    public ValueTask<RuntimeStorePage<WorkflowExecutableSourceReference>> ListByArtifactPageAsync(
        WorkflowExecutableSourceReferenceArtifactPageQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        lock (_gate)
            return ValueTask.FromResult(Page(
                query,
                $"source-reference:artifact:{query.ArtifactId}",
                _references.Values.Where(reference => string.Equals(reference.ArtifactId, query.ArtifactId, StringComparison.Ordinal))));
    }

    public ValueTask<RuntimeStorePage<WorkflowExecutableSourceReference>> ListByDefinitionVersionPageAsync(
        WorkflowExecutableSourceReferenceDefinitionVersionPageQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        lock (_gate)
            return ValueTask.FromResult(Page(
                query,
                $"source-reference:definition-version:{query.DefinitionVersionId}",
                _references.Values.Where(reference =>
                    string.Equals(reference.DefinitionVersionId, query.DefinitionVersionId, StringComparison.Ordinal))));
    }

    public ValueTask<RuntimeStorePage<WorkflowExecutableSourceReference>> ListPageAsync(
        WorkflowExecutableSourceReferencePageQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        lock (_gate)
            return ValueTask.FromResult(Page(
                query,
                $"source-reference:scope:{query.Scope?.ToString() ?? "*"}:live:{query.LiveOnly}:asof:{query.Now?.ToUniversalTime():O}" +
                (query.DefinitionId is null ? string.Empty : $":definition:{query.DefinitionId}"),
                _references.Values
                    .Where(reference => query.DefinitionId is null ||
                                        string.Equals(reference.DefinitionId, query.DefinitionId, StringComparison.Ordinal))
                    .Where(reference => query.Scope is null || reference.Scope == query.Scope)
                    .Where(reference => !query.LiveOnly || reference.IsLive(query.Now!.Value))));
    }

    public ValueTask<bool> RetireAsync(string sourceReferenceId, DateTimeOffset deletedAt, string? reason = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceReferenceId);

        lock (_gate)
        {
            if (!_references.TryGetValue(sourceReferenceId, out var reference))
                return ValueTask.FromResult(false);

            _references[sourceReferenceId] = reference.Retire(deletedAt, reason);
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<bool> TryRetireAsync(
        WorkflowExecutableSourceReference expectedLiveReference,
        WorkflowExecutableSourceReference retiredReference,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedLiveReference);
        ArgumentNullException.ThrowIfNull(retiredReference);
        cancellationToken.ThrowIfCancellationRequested();
        if (expectedLiveReference.DeletedAt is not null ||
            retiredReference.DeletedAt is null ||
            !WorkflowExecutableSourceReferenceComparer.SameIdentity(expectedLiveReference, retiredReference))
            return ValueTask.FromResult(false);

        lock (_gate)
        {
            if (!_references.TryGetValue(expectedLiveReference.SourceReferenceId, out var current) ||
                !WorkflowExecutableSourceReferenceComparer.SameSnapshot(current, expectedLiveReference))
                return ValueTask.FromResult(false);

            _references[expectedLiveReference.SourceReferenceId] = retiredReference;
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<bool> TryRestoreAsync(
        WorkflowExecutableSourceReference expectedRetiredReference,
        WorkflowExecutableSourceReference restoredReference,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedRetiredReference);
        ArgumentNullException.ThrowIfNull(restoredReference);
        cancellationToken.ThrowIfCancellationRequested();
        if (expectedRetiredReference.DeletedAt is null ||
            restoredReference.DeletedAt is not null ||
            !WorkflowExecutableSourceReferenceComparer.SameIdentity(expectedRetiredReference, restoredReference))
            return ValueTask.FromResult(false);

        lock (_gate)
        {
            if (!_references.TryGetValue(expectedRetiredReference.SourceReferenceId, out var current) ||
                !WorkflowExecutableSourceReferenceComparer.SameSnapshot(current, expectedRetiredReference))
                return ValueTask.FromResult(false);

            _references[expectedRetiredReference.SourceReferenceId] = restoredReference;
            return ValueTask.FromResult(true);
        }
    }

    public ValueTask<bool> TryDeleteDoomedAsync(
        WorkflowExecutableSourceReference expectedDoomedReference,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedDoomedReference);
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_references.TryGetValue(expectedDoomedReference.SourceReferenceId, out var current) ||
                !WorkflowExecutableSourceReferenceComparer.SameSnapshot(current, expectedDoomedReference) ||
                current.IsLive(now))
                return ValueTask.FromResult(false);

            return ValueTask.FromResult(_references.Remove(current.SourceReferenceId));
        }
    }

    public ValueTask<IReadOnlyCollection<string>> DeleteExpiredOrRetiredAsync(
        WorkflowExecutableSourceReferenceCleanupBatch batch,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        lock (_gate)
        {
            var expired = _references.Values
                .Where(reference => reference.IsExpired(now))
                .Select(reference => reference.SourceReferenceId)
                .Order(StringComparer.Ordinal)
                .Take(batch.Limit)
                .ToArray();
            var retired = _references.Values
                .Where(reference => reference.DeletedAt is not null && !reference.IsExpired(now))
                .Select(reference => reference.SourceReferenceId)
                .Order(StringComparer.Ordinal)
                .Take(batch.Limit - expired.Length)
                .ToArray();
            var doomed = expired.Concat(retired).ToArray();

            foreach (var id in doomed)
                _references.Remove(id);

            return ValueTask.FromResult<IReadOnlyCollection<string>>(doomed);
        }
    }

    public ValueTask<IReadOnlyCollection<string>> ListUnreferencedArtifactIdsAsync(
        WorkflowExecutableArtifactCandidateBatch candidates,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        lock (_gate)
        {
            var liveArtifactIds = _references.Values
                .Where(reference => reference.IsLive(now))
                .Select(reference => reference.ArtifactId)
                .ToHashSet(StringComparer.Ordinal);

            return ValueTask.FromResult<IReadOnlyCollection<string>>(
                candidates.ArtifactIds.Where(artifactId => !liveArtifactIds.Contains(artifactId)).ToArray());
        }
    }

    private static RuntimeStorePage<WorkflowExecutableSourceReference> Page(
        RuntimeStorePageRequest query,
        string queryBinding,
        IEnumerable<WorkflowExecutableSourceReference> references)
    {
        var lastId = InMemoryRuntimeStoreContinuation.Decode(query.ContinuationToken, queryBinding, nameof(query.ContinuationToken));
        var ordered = references
            .OrderBy(reference => reference.SourceReferenceId, StringComparer.Ordinal)
            .Where(reference => lastId is null || StringComparer.Ordinal.Compare(reference.SourceReferenceId, lastId) > 0)
            .Take(query.Limit + 1)
            .ToArray();
        var items = ordered.Take(query.Limit).ToArray();
        var nextContinuation = ordered.Length > query.Limit
            ? InMemoryRuntimeStoreContinuation.Encode(queryBinding, items[^1].SourceReferenceId)
            : null;
        return new RuntimeStorePage<WorkflowExecutableSourceReference>(query, items, nextContinuation);
    }
}
