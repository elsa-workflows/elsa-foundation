using System.Text;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Persistence.EntityFramework;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

public sealed partial class EfWorkflowExecutableSourceReferenceStore(
    RuntimeDbContext context,
    IPersistenceAccessContextAccessor access,
    IRuntimeRecoveryContinuationCodec continuationCodec,
    TimeProvider? timeProvider) : IWorkflowExecutableSourceReferenceStore
{
    public EfWorkflowExecutableSourceReferenceStore(RuntimeDbContext context, IPersistenceAccessContextAccessor access,
        IRuntimeRecoveryContinuationCodec continuationCodec) : this(context, access, continuationCodec, TimeProvider.System) { }

    private const string ContinuationPurpose = "ef-runtime-source-reference-page-v1";
    private readonly IRuntimeRecoveryContinuationCodec continuationCodec = continuationCodec;
    private readonly TimeProvider timeProvider = timeProvider ?? TimeProvider.System;
    public async ValueTask SaveAsync(WorkflowExecutableSourceReference reference, CancellationToken cancellationToken = default)
    {
        Validate(reference);
        if (reference.PublicationScope is not null) throw new NotSupportedException("Generic source saves cannot assert protected logical publication scope.");
        var scope = ScopeForWrite(reference);
        var id = CreateId(scope, reference.SourceReferenceId);
        context.ChangeTracker.Clear();
        await using var transaction = await RuntimeArtifactEfPersistenceBoundary.QueryAsync(
            context,
            "saving",
            reference.SourceReferenceId,
            () => context.Database.BeginTransactionAsync(cancellationToken));
        try
        {
            var existing = await RuntimeArtifactEfPersistenceBoundary.QueryAsync(
                context,
                "saving",
                reference.SourceReferenceId,
                () => RowsOf(scope, reference.SourceReferenceId).AsNoTracking().SingleOrDefaultAsync(cancellationToken));
            if (existing is not null)
            {
                _ = Read(existing, scope, reference.SourceReferenceId);
                throw new InvalidOperationException($"Workflow executable source reference '{reference.SourceReferenceId}' already exists; source references are create-only.");
            }
            await EfExecutableActivityTemplateStore.StageSourceTemplateFenceAsync(context, scope, reference.ArtifactId, cancellationToken);
            context.WorkflowExecutableSourceReferences.Add(ToEntity(reference, scope, id));
            await RuntimeArtifactEfPersistenceBoundary.ExecuteAsync(
                context, "saving", reference.SourceReferenceId, () => context.SaveChangesAsync(cancellationToken));
            await RuntimeArtifactEfPersistenceBoundary.ExecuteAsync(
                context, "saving", reference.SourceReferenceId, () => transaction.CommitAsync(cancellationToken));
        }
        catch (Exception exception) when (EfRelationalExceptionClassifier.IsSaveConflict(exception, EfWriteConflict.UniqueKey))
        { context.ChangeTracker.Clear(); throw new InvalidOperationException("The workflow executable source reference already exists; source references are create-only.", exception); }
        // Already normalized by an inner call: rethrow rather than let the clause below wrap it a second time,
        // which it would, because this store's exception derives from InvalidOperationException and carries the
        // provider failure as its inner.
        catch (RuntimeArtifactEntityFrameworkPersistenceException) { throw; }
        catch (Exception exception) when (EfRelationalExceptionClassifier.IsProviderFailure(exception))
        { context.ChangeTracker.Clear(); throw NormalizeProviderFailure("saving", reference.SourceReferenceId, exception); }
        catch { context.ChangeTracker.Clear(); throw; }
    }

    /// <summary>The context this store reads and stages through.</summary>
    internal RuntimeDbContext Context => context;
    internal PersistenceAccessContext AccessContext => access.Current;
    internal async Task<(WorkflowExecutableSourceReferenceEntity Row, WorkflowExecutableSourceReference Value)?> ReadPhysicalMaintenanceSourceAsync(
        string scope, string sourceReferenceId, CancellationToken cancellationToken, bool shareLock = false)
    {
        if (RequireScope() != scope) throw new InvalidOperationException("Template maintenance source scope changed.");
        var id = CreateId(scope, sourceReferenceId);
        var row = shareLock
            ? await AdmissionRowLock.ReadAsync<WorkflowExecutableSourceReferenceEntity>(context, id, cancellationToken)
            : await context.WorkflowExecutableSourceReferences.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken);
        return row is null ? null : (row, Read(row, scope, sourceReferenceId));
    }

    internal async Task<IReadOnlyCollection<WorkflowExecutableSourceReference>> ReadMaintenanceSourcesAsync(string scope, CancellationToken cancellationToken)
    {
        if (RequireScope() != scope) throw new InvalidOperationException("Template maintenance reference scope changed.");
        var rows = await EfExecutableActivityTemplateStore.ReadCheckedMaintenanceRowsAsync<WorkflowExecutableSourceReferenceEntity>(context, scope, cancellationToken);
        return rows.Select(row => Read(row, scope, EfExecutableActivityTemplateStore.DecodeMaintenanceId(row.SourceReferenceId))).ToArray();
    }

    internal string ScopeForPublication(WorkflowExecutableSourceReference reference) => ScopeForWrite(reference);

    // Cohort acceptance must resolve publications in its own selected access boundary, even when a
    // caller supplies a native reader over this context with a different ambient accessor.
    internal EfWorkflowExecutableSourceReferenceStore WithAccess(IPersistenceAccessContextAccessor accessor) =>
        new(context, accessor, continuationCodec, timeProvider);

    /// <summary>
    /// Stages a create-only source reference in the caller's open transaction without saving. A live reference
    /// already carrying the same identity and artifact is adopted with Created=false and its persisted payload:
    /// it is the one a previous attempt committed. Strict live mode also checks the complete source payload
    /// and expiry, except retry CreatedAt/PublishedAt timestamps. Anything else under that id is a conflict.
    /// </summary>
    internal async Task<(bool Created, WorkflowExecutableSourceReference Reference)> StageCreateOrAdoptAsync(
        WorkflowExecutableSourceReference reference, CancellationToken cancellationToken, TimeProvider? liveClock = null, bool scopedPublication = false)
    {
        Validate(reference);
        if (reference.PublicationScope is not null && !scopedPublication)
            throw new NotSupportedException("Logical publication scope requires the selected fenced source writer.");
        var scope = ScopeForWrite(reference);
        var id = CreateId(scope, reference.SourceReferenceId);
        var existing = await RuntimeArtifactEfPersistenceBoundary.QueryAsync(
            context,
            "saving",
            reference.SourceReferenceId,
            () => liveClock is null ? RowsOf(scope, reference.SourceReferenceId).AsNoTracking().SingleOrDefaultAsync(cancellationToken)
                : context.WorkflowExecutableSourceReferences.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, cancellationToken));
        if (liveClock is not null && !reference.IsLive(liveClock.GetUtcNow()))
            throw new InvalidOperationException("The proposed template source reference is no longer live.");
        if (existing is null)
        {
            await EfExecutableActivityTemplateStore.StageSourceTemplateFenceAsync(context, scope, reference.ArtifactId, cancellationToken);
            context.WorkflowExecutableSourceReferences.Add(ToEntity(reference, scope, id));
            return (true, reference);
        }

        var current = Read(existing, scope, reference.SourceReferenceId);
        if (liveClock is not null && (!current.IsLive(liveClock.GetUtcNow()) ||
                !WorkflowExecutableSourceReferenceComparer.SameIdentity(current,
                    reference with { CreatedAt = current.CreatedAt, PublishedAt = current.PublishedAt })))
            throw new InvalidOperationException("The template source reference conflicts or is no longer live.");
        if (current.DeletedAt is not null || !SameArtifactBinding(current, reference))
            throw new InvalidOperationException(
                $"Workflow executable source reference '{reference.SourceReferenceId}' already exists for different material; source references are create-only.");
        await EfExecutableActivityTemplateStore.StageSourceTemplateFenceAsync(context, scope, reference.ArtifactId, cancellationToken);
        // Adoption is a root write too. Fence a concurrent retirement/replacement of this exact row
        // in the same commit as the native material revision, without rewriting its source payload.
        context.Attach(existing);
        context.Entry(existing).Property(row => row.SchemaVersion).CurrentValue =
            SourcePublicationWriteVersion.For(context, current, existing.SchemaVersion);
        existing.Revision = checked(existing.Revision + 1);
        context.Entry(existing).Property(row => row.Revision).IsModified = true;
        return (false, current);
    }

    // Timestamps are deliberately excluded: a retry of the same publication may re-mint them, but it cannot
    // move the reference to another artifact, definition version or tenant without being a different reference.
    private static bool SameArtifactBinding(WorkflowExecutableSourceReference current, WorkflowExecutableSourceReference candidate) =>
        StringComparer.Ordinal.Equals(current.ArtifactId, candidate.ArtifactId) &&
        StringComparer.Ordinal.Equals(current.ArtifactVersion, candidate.ArtifactVersion) &&
        StringComparer.Ordinal.Equals(current.SourceKind, candidate.SourceKind) &&
        StringComparer.Ordinal.Equals(current.SourceId, candidate.SourceId) &&
        StringComparer.Ordinal.Equals(current.SourceVersion, candidate.SourceVersion) &&
        StringComparer.Ordinal.Equals(current.DefinitionId, candidate.DefinitionId) &&
        StringComparer.Ordinal.Equals(current.DefinitionVersionId, candidate.DefinitionVersionId) &&
        StringComparer.Ordinal.Equals(current.TenantId, candidate.TenantId) &&
        current.PublicationScope == candidate.PublicationScope &&
        current.Scope == candidate.Scope;

    public async ValueTask<WorkflowExecutableSourceReference?> FindAsync(string sourceReferenceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceReferenceId);
        var scope = RequireScope();
        var row = await RuntimeArtifactEfPersistenceBoundary.QueryAsync(
            context,
            "finding",
            sourceReferenceId,
            () => RowsOf(scope, sourceReferenceId).AsNoTracking().SingleOrDefaultAsync(cancellationToken));
        return row is null ? null : Read(row, scope, sourceReferenceId);
    }

    public ValueTask<RuntimeStorePage<WorkflowExecutableSourceReference>> ListByArtifactPageAsync(
        WorkflowExecutableSourceReferenceArtifactPageQuery query,
        CancellationToken cancellationToken = default) =>
        Page(query, Route.Artifact, query.ArtifactId, null, null, cancellationToken);

    public ValueTask<RuntimeStorePage<WorkflowExecutableSourceReference>> ListByDefinitionVersionPageAsync(
        WorkflowExecutableSourceReferenceDefinitionVersionPageQuery query,
        CancellationToken cancellationToken = default) =>
        Page(query, Route.DefinitionVersion, null, query.DefinitionVersionId, null, cancellationToken);

    public ValueTask<RuntimeStorePage<WorkflowExecutableSourceReference>> ListPageAsync(
        WorkflowExecutableSourceReferencePageQuery query,
        CancellationToken cancellationToken = default) =>
        Page(query, Route.All, null, null, query, cancellationToken);

    private async ValueTask<RuntimeStorePage<WorkflowExecutableSourceReference>> Page(RuntimeStorePageRequest request, Route route, string? artifact, string? definition, WorkflowExecutableSourceReferencePageQuery? all, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var accessContext = access.Current;
        var acrossScopes = accessContext.AcrossScopes;
        if (acrossScopes && route != Route.DefinitionVersion)
            throw new InvalidOperationException("EF workflow executable source-reference paging permits across-scope access only for definition-version queries.");
        var scope = accessContext.Scope?.Value;
        if (!acrossScopes && scope is null)
            throw new InvalidOperationException("EF workflow executable source-reference paging requires one explicit persistence scope.");
        var binding = BuildBinding(route, scope, artifact, definition, all, accessContext);
        var cursor = Decode(request.ContinuationToken, binding);
        var query = context.WorkflowExecutableSourceReferences.AsNoTracking().AsQueryable();
        if (!acrossScopes)
            query = query.Where(x => x.ScopeKeyHash == Hash(scope!) && x.ScopeKey == Encode(scope!));
        if (artifact is not null)
            query = query.Where(x => x.ArtifactIdHash == EfRelationalIdentity.Hash(artifact) && x.ArtifactId == Encode(artifact));
        if (definition is not null)
            query = query.Where(x => x.DefinitionVersionIdHash == EfRelationalIdentity.Hash(definition) && x.DefinitionVersionId == Encode(definition));
        if (all?.DefinitionId is { } definitionId)
            query = query.Where(x => x.DefinitionIdHash == EfRelationalIdentity.Hash(definitionId) && x.DefinitionId == Encode(definitionId));
        if (all?.Scope is { } sourceScope)
            query = query.Where(x => x.Scope == sourceScope.ToString());
        if (all?.LiveOnly == true)
            query = query.Where(x => !x.IsRetired && (x.ExpiresAtUtcTicks == null || x.ExpiresAtUtcTicks > all.Now!.Value.UtcTicks));
        if (cursor is not null)
            query = acrossScopes
                ? query.Where(x =>
                    x.ScopeKeyOrderKey.CompareTo(cursor.ScopeKeyOrderKey) > 0 ||
                    x.ScopeKeyOrderKey == cursor.ScopeKeyOrderKey &&
                    (x.SourceReferenceIdOrderKey.CompareTo(cursor.Key) > 0 ||
                     x.SourceReferenceIdOrderKey == cursor.Key && x.Id.CompareTo(cursor.Id) > 0))
                : query.Where(x => x.SourceReferenceIdOrderKey.CompareTo(cursor.Key) > 0);
        var ordered = acrossScopes
            ? query.OrderBy(x => x.ScopeKeyOrderKey).ThenBy(x => x.SourceReferenceIdOrderKey).ThenBy(x => x.Id)
            : query.OrderBy(x => x.SourceReferenceIdOrderKey).ThenBy(x => x.Id);
        var rows = await RuntimeArtifactEfPersistenceBoundary.QueryAsync(
            context,
            "listing",
            binding,
            () => ordered.Take(request.Limit + 1).ToArrayAsync(cancellationToken));
        var hasMore = rows.Length > request.Limit;
        if (hasMore)
            rows = rows[..request.Limit];
        var items = rows.Select(x => Read(x, acrossScopes ? EfRelationalIdentity.Decode(x.ScopeKey) : scope!, Decode(x.SourceReferenceId))).ToArray();
        var next = hasMore
            ? EncodeCursor(binding, rows[^1].ScopeKeyOrderKey, rows[^1].SourceReferenceIdOrderKey, rows[^1].Id)
            : null;
        return new RuntimeStorePage<WorkflowExecutableSourceReference>(request, items, next);
    }

    public async ValueTask<bool> RetireAsync(string sourceReferenceId, DateTimeOffset deletedAt, string? reason = null, CancellationToken cancellationToken = default)
    {
        context.ChangeTracker.Clear();
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceReferenceId);
        var scope = RequireScope();
        try
        {
            var row = await RuntimeArtifactEfPersistenceBoundary.QueryAsync(
                context,
                "retiring",
                sourceReferenceId,
                () => RowsOf(scope, sourceReferenceId).SingleOrDefaultAsync(cancellationToken));
            if (row is null)
            {
                context.ChangeTracker.Clear();
                return false;
            }
            var current = Read(row, scope, sourceReferenceId);
            if (current.DeletedAt is not null)
            {
                context.ChangeTracker.Clear();
                return true;
            }
            Copy(row, current.Retire(deletedAt, reason), scope);
            await using var transaction = await RuntimeArtifactEfPersistenceBoundary.QueryAsync(
                context, "retiring", sourceReferenceId, () => context.Database.BeginTransactionAsync(cancellationToken));
            await RuntimeArtifactEfPersistenceBoundary.ExecuteAsync(
                context, "retiring", sourceReferenceId, () => context.SaveChangesAsync(cancellationToken));
            await RuntimeArtifactEfPersistenceBoundary.ExecuteAsync(
                context, "retiring", sourceReferenceId, () => transaction.CommitAsync(cancellationToken));
            context.ChangeTracker.Clear();
            return true;
        }
        catch (DbUpdateConcurrencyException) { context.ChangeTracker.Clear(); return false; }
        // Already normalized by an inner call: rethrow rather than let the clause below wrap it a second time,
        // which it would, because this store's exception derives from InvalidOperationException and carries the
        // provider failure as its inner.
        catch (RuntimeArtifactEntityFrameworkPersistenceException) { throw; }
        catch (Exception exception) when (EfRelationalExceptionClassifier.IsProviderFailure(exception)) { context.ChangeTracker.Clear(); throw NormalizeProviderFailure("retiring", sourceReferenceId, exception); }
        catch { context.ChangeTracker.Clear(); throw; }
    }

    public ValueTask<bool> TryRetireAsync(
        WorkflowExecutableSourceReference expectedLiveReference,
        WorkflowExecutableSourceReference retiredReference,
        CancellationToken cancellationToken = default) =>
        TryReplace(expectedLiveReference, retiredReference, false, cancellationToken);

    public ValueTask<bool> TryRestoreAsync(
        WorkflowExecutableSourceReference expectedRetiredReference,
        WorkflowExecutableSourceReference restoredReference,
        CancellationToken cancellationToken = default) =>
        TryReplace(expectedRetiredReference, restoredReference, true, cancellationToken);

    private async ValueTask<bool> TryReplace(WorkflowExecutableSourceReference expected, WorkflowExecutableSourceReference replacement, bool restore, CancellationToken cancellationToken)
    {
        context.ChangeTracker.Clear();
        Validate(expected);
        Validate(replacement);
        var valid = WorkflowExecutableSourceReferenceComparer.SameIdentity(expected, replacement) &&
                    (restore
                        ? expected.DeletedAt is not null && replacement.DeletedAt is null
                        : expected.DeletedAt is null && replacement.DeletedAt is not null);
        if (!valid)
            return false;
        var scope = RequireScope();
        try
        {
            var row = await RuntimeArtifactEfPersistenceBoundary.QueryAsync(
                context,
                restore ? "restoring" : "retiring",
                expected.SourceReferenceId,
                () => RowsOf(scope, expected.SourceReferenceId).SingleOrDefaultAsync(cancellationToken));
            if (row is null)
            {
                context.ChangeTracker.Clear();
                return false;
            }
            var current = Read(row, scope, expected.SourceReferenceId);
            if (!WorkflowExecutableSourceReferenceComparer.SameSnapshot(current, expected))
            {
                context.ChangeTracker.Clear();
                return false;
            }
            Copy(row, replacement, scope);
            await RuntimeArtifactEfPersistenceBoundary.ExecuteAsync(
                context,
                restore ? "restoring" : "retiring",
                expected.SourceReferenceId,
                () => context.SaveChangesAsync(cancellationToken));
            context.ChangeTracker.Clear();
            return true;
        }
        catch (DbUpdateConcurrencyException) { context.ChangeTracker.Clear(); return false; }
        // Already normalized by an inner call: rethrow rather than let the clause below wrap it a second time,
        // which it would, because this store's exception derives from InvalidOperationException and carries the
        // provider failure as its inner.
        catch (RuntimeArtifactEntityFrameworkPersistenceException) { throw; }
        catch (Exception exception) when (EfRelationalExceptionClassifier.IsProviderFailure(exception)) { context.ChangeTracker.Clear(); throw NormalizeProviderFailure(restore ? "restoring" : "retiring", expected.SourceReferenceId, exception); }
        catch { context.ChangeTracker.Clear(); throw; }
    }

    /// <summary>
    /// Stages a move of one source reference in the caller's transaction, which <c>EfWorkflowActivationSwitch</c> shares
    /// with a slot switch (#2230): <paramref name="next"/> says what the reference becomes, or <see langword="null"/> to leave
    /// it. The row is written at the revision read, so a writer that changed it first makes the caller's commit lose.
    /// </summary>
    internal async ValueTask StageMoveAsync(
        string sourceReferenceId,
        Func<WorkflowExecutableSourceReference, WorkflowExecutableSourceReference?> next,
        CancellationToken cancellationToken)
    {
        var scope = RequireScope();
        var row = await RowsOf(scope, sourceReferenceId).SingleOrDefaultAsync(cancellationToken);
        if (row is not null && next(Read(row, scope, sourceReferenceId)) is { } moved)
            Copy(row, moved, scope);
    }

    public async ValueTask<bool> TryDeleteDoomedAsync(WorkflowExecutableSourceReference expectedDoomedReference,
        DateTimeOffset now, WorkflowExecutableDeletionGuard deletionGuard, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedDoomedReference); ArgumentNullException.ThrowIfNull(deletionGuard);
        cancellationToken.ThrowIfCancellationRequested();
        if (expectedDoomedReference.ArtifactId != deletionGuard.ArtifactId)
            throw new ArgumentException("The reference and deletion guard differ.", nameof(deletionGuard));
        try
        {
            return await new EfWorkflowExecutableStore(context, access).ExecuteUnderDeletionGuardAsync(deletionGuard, now, async () =>
            {
                Validate(expectedDoomedReference);
                var scope = RequireScope();
                var row = await RowsOf(scope, expectedDoomedReference.SourceReferenceId).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
                if (row is null) return false;
                var current = Read(row, scope, expectedDoomedReference.SourceReferenceId);
                if (!WorkflowExecutableSourceReferenceComparer.SameSnapshot(current, expectedDoomedReference) || current.IsLive(now)) return false;
                return await context.WorkflowExecutableSourceReferences.Where(candidate => candidate.Id == row.Id &&
                    candidate.Revision == row.Revision && candidate.IncarnationId == row.IncarnationId)
                    .ExecuteDeleteAsync(cancellationToken) == 1;
            }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (RuntimeArtifactEntityFrameworkPersistenceException) { throw; }
        catch (Exception exception) when (exception is IOException or OperationCanceledException || EfRelationalExceptionClassifier.IsProviderFailure(exception))
        { context.ChangeTracker.Clear(); throw NormalizeProviderFailure("guarded reference cleanup", expectedDoomedReference.SourceReferenceId, exception); }
    }

    public async ValueTask<bool> TryDeleteDoomedAsync(WorkflowExecutableSourceReference expectedDoomedReference, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        context.ChangeTracker.Clear();
        ArgumentNullException.ThrowIfNull(expectedDoomedReference);
        Validate(expectedDoomedReference);
        var scope = RequireScope();
        var sourceReferenceId = expectedDoomedReference.SourceReferenceId;
        var row = await RuntimeArtifactEfPersistenceBoundary.QueryAsync(
            context,
            "cleaning up",
            sourceReferenceId,
            () => RowsOf(scope, sourceReferenceId).SingleOrDefaultAsync(cancellationToken));
        if (row is null)
            return false;
        WorkflowExecutableSourceReference current;
        try { current = Read(row, scope, sourceReferenceId); }
        catch { context.ChangeTracker.Clear(); throw; }
        // The retired-or-expired check runs against the row as it is now. The row stays tracked with the revision and
        // incarnation it was read at, both concurrency tokens, so a restore landing between this read and the delete
        // fails the delete instead of losing to it.
        if (!WorkflowExecutableSourceReferenceComparer.SameSnapshot(current, expectedDoomedReference) || current.IsLive(now))
        {
            context.ChangeTracker.Clear();
            return false;
        }
        return await TryRemoveValidatedRowAsync(row, sourceReferenceId, cancellationToken);
    }

    public async ValueTask<IReadOnlyCollection<string>> DeleteExpiredOrRetiredAsync(WorkflowExecutableSourceReferenceCleanupBatch batch, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        context.ChangeTracker.Clear();
        ArgumentNullException.ThrowIfNull(batch);
        var scope = RequireScope();
        try
        {
            var query = context.WorkflowExecutableSourceReferences.Where(x => (x.ExpiresAtUtcTicks != null && x.ExpiresAtUtcTicks <= now.UtcTicks) || x.IsRetired);
            query = query.Where(x => x.ScopeKeyHash == Hash(scope) && x.ScopeKey == Encode(scope));
            var rows = await RuntimeArtifactEfPersistenceBoundary.QueryAsync(
                context,
                "cleaning up",
                scope,
                () => query.OrderBy(x => x.ExpiresAtUtcTicks).ThenBy(x => x.SourceReferenceIdOrderKey).Take(batch.Limit).ToArrayAsync(cancellationToken));
            var deleted = new List<string>(rows.Length);
            foreach (var row in rows)
            {
                var current = Read(row, scope, Decode(row.SourceReferenceId));
                if (await TryDeleteCapturedAsync(current.SourceReferenceId, row.IncarnationId, row.Revision, cancellationToken))
                    deleted.Add(current.SourceReferenceId);
            }
            context.ChangeTracker.Clear();
            return deleted;
        }
        // Already normalized by an inner call: rethrow rather than let the clause below wrap it a second time,
        // which it would, because this store's exception derives from InvalidOperationException and carries the
        // provider failure as its inner.
        catch (RuntimeArtifactEntityFrameworkPersistenceException) { throw; }
        catch (Exception exception) when (EfRelationalExceptionClassifier.IsProviderFailure(exception))
        {
            context.ChangeTracker.Clear();
            throw NormalizeProviderFailure("cleaning up", scope, exception);
        }
        catch
        {
            context.ChangeTracker.Clear();
            throw;
        }
    }

    private async ValueTask<bool> TryDeleteCapturedAsync(string sourceReferenceId, string expectedIncarnationId, long expectedRevision, CancellationToken cancellationToken)
    {
        var scope = RequireScope();
        context.ChangeTracker.Clear();
        var row = await RuntimeArtifactEfPersistenceBoundary.QueryAsync(
            context,
            "cleaning up",
            sourceReferenceId,
            () => RowsOf(scope, sourceReferenceId).SingleOrDefaultAsync(cancellationToken));
        if (row is null || row.IncarnationId != expectedIncarnationId || row.Revision != expectedRevision)
        {
            context.ChangeTracker.Clear();
            return false;
        }
        try { _ = Read(row, scope, sourceReferenceId); }
        catch { context.ChangeTracker.Clear(); throw; }
        return await TryRemoveValidatedRowAsync(row, sourceReferenceId, cancellationToken);
    }

    /// <summary>
    /// Deletes a tracked row, already decoded and validated by the caller, at the revision and incarnation it was read at. Both are concurrency tokens, so a row
    /// that changed since the read (restored, retired again, recreated) makes the delete a no-op.
    /// </summary>
    private async ValueTask<bool> TryRemoveValidatedRowAsync(WorkflowExecutableSourceReferenceEntity row, string sourceReferenceId, CancellationToken cancellationToken)
    {
        context.Remove(row);
        try
        {
            await using var transaction = await RuntimeArtifactEfPersistenceBoundary.QueryAsync(
                context, "cleaning up", sourceReferenceId, () => context.Database.BeginTransactionAsync(cancellationToken));
            await RuntimeArtifactEfPersistenceBoundary.ExecuteAsync(
                context, "cleaning up", sourceReferenceId, () => context.SaveChangesAsync(cancellationToken));
            await RuntimeArtifactEfPersistenceBoundary.ExecuteAsync(
                context, "cleaning up", sourceReferenceId, () => transaction.CommitAsync(cancellationToken));
            context.ChangeTracker.Clear();
            return true;
        }
        catch (DbUpdateConcurrencyException) { context.ChangeTracker.Clear(); return false; }
        // Already normalized by an inner call: rethrow rather than let the clause below wrap it a second time,
        // which it would, because this store's exception derives from InvalidOperationException and carries the
        // provider failure as its inner.
        catch (RuntimeArtifactEntityFrameworkPersistenceException) { throw; }
        catch (Exception exception) when (EfRelationalExceptionClassifier.IsProviderFailure(exception)) { context.ChangeTracker.Clear(); throw NormalizeProviderFailure("cleaning up", sourceReferenceId, exception); }
        catch { context.ChangeTracker.Clear(); throw; }
    }

    public async ValueTask<IReadOnlyCollection<string>> ListUnreferencedArtifactIdsAsync(WorkflowExecutableArtifactCandidateBatch candidates, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        cancellationToken.ThrowIfCancellationRequested();
        var scope = RequireScope();
        var scopeHash = Hash(scope);
        var scopeKey = Encode(scope);
        var unreferenced = new List<string>(candidates.ArtifactIds.Count);
        foreach (var candidate in candidates.ArtifactIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidateHash = Hash(candidate);
            var referenced = await RuntimeArtifactEfPersistenceBoundary.QueryAsync(
                context,
                "checking references",
                candidate,
                () => context.WorkflowExecutableSourceReferences
                    .AsNoTracking()
                    .Where(x =>
                        x.ScopeKeyHash == scopeHash &&
                        x.ScopeKey == scopeKey &&
                        !x.IsRetired &&
                        (x.ExpiresAtUtcTicks == null || x.ExpiresAtUtcTicks > now.UtcTicks) &&
                        x.ArtifactIdHash == candidateHash &&
                        x.ArtifactId == Encode(candidate))
                    .OrderBy(x => x.SourceReferenceIdOrderKey)
                    .Select(x => x.Id)
                    .Take(1)
                    .ToArrayAsync(cancellationToken));
            if (referenced.Length == 0)
                unreferenced.Add(candidate);
        }

        return unreferenced;
    }

    // The one lookup for a source reference's row: identity, scope and both hashed projections must all match.
    private IQueryable<WorkflowExecutableSourceReferenceEntity> RowsOf(string scope, string sourceReferenceId)
    {
        var id = CreateId(scope, sourceReferenceId);
        var scopeHash = Hash(scope);
        var scopeKey = Encode(scope);
        var idHash = Hash(sourceReferenceId);
        var encodedId = Encode(sourceReferenceId);
        return context.WorkflowExecutableSourceReferences.Where(x =>
            x.Id == id &&
            x.ScopeKeyHash == scopeHash &&
            x.ScopeKey == scopeKey &&
            x.SourceReferenceIdHash == idHash &&
            x.SourceReferenceId == encodedId);
    }

    // Admits privileged maintenance of one partition, as every runtime artifact store does.
    private string RequireScope() => access.Current.RequireScope(admitPrivileged: true).Value;

    private string ScopeForRead() => RequireScope();
    private string ScopeForWrite(WorkflowExecutableSourceReference reference)
    {
        var scope = RequireScope();
        if (reference.PublicationScope is { } physical)
        {
            if (physical.Value != scope) throw new InvalidDataException("The logical publication differs from its actual source scope.");
        }
        else if (reference.TenantId is not null)
            access.Current.EnsureTenantScope(reference.TenantId);
        return scope;
    }
    private WorkflowExecutableSourceReferenceEntity ToEntity(WorkflowExecutableSourceReference value, string scope, string id)
    {
        var row = new WorkflowExecutableSourceReferenceEntity { Id = id, IncarnationId = NewIncarnationId() };
        Copy(row, value, scope);
        return row;
    }
    private void Copy(WorkflowExecutableSourceReferenceEntity row, WorkflowExecutableSourceReference value, string scope)
    {
        row.SourceReferenceId = Encode(value.SourceReferenceId);
        row.SourceReferenceIdHash = Hash(value.SourceReferenceId);
        row.SourceReferenceIdOrderKey = OrderKey(value.SourceReferenceId);
        row.ArtifactId = Encode(value.ArtifactId);
        row.ArtifactIdHash = Hash(value.ArtifactId);
        row.DefinitionVersionId = Encode(value.DefinitionVersionId);
        row.DefinitionVersionIdHash = Hash(value.DefinitionVersionId);
        row.DefinitionId = Encode(value.DefinitionId);
        row.DefinitionIdHash = Hash(value.DefinitionId);
        row.ScopeKey = Encode(scope);
        row.ScopeKeyHash = Hash(scope);
        row.ScopeKeyOrderKey = ScopeOrderKey(scope);
        row.Scope = value.Scope.ToString();
        row.IsRetired = value.DeletedAt is not null;
        row.ExpiresAtUtcTicks = value.ExpiresAt?.UtcTicks;
        row.ContentJson = SerializeEnvelope(value);
        row.SchemaVersion = SourcePublicationWriteVersion.For(context, value, row.SchemaVersion);
        if (row.Revision <= 0)
            row.Revision = 1;
        else
            row.Revision++;
    }
    private static WorkflowExecutableSourceReference Read(WorkflowExecutableSourceReferenceEntity row, string expectedScope, string expectedId, RuntimeSourceReadLimits? sourceLimits = null)
    {
        try
        {
            if (EfSchemaVersion.NotReadable(RuntimeArtifactEfModule.Chain, row.SchemaVersion) ||
                row.Id != CreateId(expectedScope, expectedId) ||
                row.SourceReferenceId != Encode(expectedId) ||
                row.SourceReferenceIdHash != Hash(expectedId) ||
                row.SourceReferenceIdOrderKey != OrderKey(expectedId) ||
                row.ScopeKey != Encode(expectedScope) ||
                row.ScopeKeyHash != Hash(expectedScope) ||
                row.ScopeKeyOrderKey != ScopeOrderKey(expectedScope) ||
                row.ArtifactIdHash != Hash(Decode(row.ArtifactId)) ||
                row.DefinitionIdHash != Hash(Decode(row.DefinitionId)) ||
                row.DefinitionVersionIdHash != Hash(Decode(row.DefinitionVersionId)) ||
                row.Revision <= 0 || string.IsNullOrWhiteSpace(row.IncarnationId))
                throw new InvalidDataException("The persisted workflow executable source reference row is corrupt.");
            var content = RuntimeArtifactEfModule.Chain.Upcast<WorkflowExecutableSourceReferenceEntity>(row.SchemaVersion,
                (nameof(row.ContentJson), row.ContentJson))[nameof(row.ContentJson)]!;
            WorkflowExecutableSourceReference value;
            if (sourceLimits is null)
            {
                using var envelopeDocument = JsonDocument.Parse(content);
                var envelope = envelopeDocument.RootElement;
                if (!StringComparer.Ordinal.Equals(ReadString(envelope, "collection"), "workflowExecutableSourceReference") ||
                    !StringComparer.Ordinal.Equals(Decode(ReadString(envelope, "artifactId")), Decode(row.ArtifactId)) ||
                    !envelope.TryGetProperty("reference", out var reference) || reference.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("The persisted workflow executable source reference envelope projection is corrupt.");
                value = RuntimeArtifactJson.Deserialize<WorkflowExecutableSourceReference>(reference.GetRawText());
            }
            else
            {
                using var document = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = sourceLimits.MaxJsonDepth }); var envelope = document.RootElement;
                if (envelope.EnumerateObject().Any(property => property.Name is not ("collection" or "artifactId" or "reference")))
                    throw new RuntimeSourceReadException("runtime_source_reference_envelope_unsupported", true);
                if (!envelope.TryGetProperty("collection", out _) || !envelope.TryGetProperty("artifactId", out _) || !envelope.TryGetProperty("reference", out _))
                    throw new RuntimeSourceReadException("runtime_source_stored_content_invalid");
                if (envelope.GetProperty("collection").GetString() != "workflowExecutableSourceReference" || Decode(envelope.GetProperty("artifactId").GetString()!) != Decode(row.ArtifactId))
                    throw new InvalidDataException("The persisted workflow executable source reference envelope projection is corrupt.");
                value = RuntimeArtifactJson.DeserializeBounded<WorkflowExecutableSourceReference>(envelope.GetProperty("reference").GetRawText(), sourceLimits.MaxJsonDepth);
            }
            Validate(value);
            if ((value.PublicationScope is { } physical ? physical.Value != expectedScope : value.TenantId is not null && value.TenantId != expectedScope) ||
                EfRelationalIdentity.Decode(row.ScopeKey) != expectedScope ||
                value.SourceReferenceId != expectedId ||
                value.ArtifactId != Decode(row.ArtifactId) ||
                value.DefinitionId != Decode(row.DefinitionId) ||
                value.DefinitionVersionId != Decode(row.DefinitionVersionId) ||
                value.Scope.ToString() != row.Scope ||
                row.ExpiresAtUtcTicks != value.ExpiresAt?.UtcTicks ||
                row.IsRetired != (value.DeletedAt is not null))
                throw new InvalidDataException("The persisted workflow executable source reference projection is corrupt.");
            return value;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException or NotSupportedException or FormatException or OverflowException)
        {
            throw new InvalidDataException("The persisted workflow executable source reference payload is corrupt.", exception);
        }
    }
    private static void Validate(WorkflowExecutableSourceReference value)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentException.ThrowIfNullOrWhiteSpace(value.SourceReferenceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(value.ArtifactId);
        ArgumentException.ThrowIfNullOrWhiteSpace(value.SourceKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(value.SourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(value.DefinitionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(value.DefinitionVersionId);
        ValidateBound(value.SourceReferenceId, nameof(value.SourceReferenceId));
        ValidateBound(value.ArtifactId, nameof(value.ArtifactId));
        ValidateBound(value.DefinitionId, nameof(value.DefinitionId));
        ValidateBound(value.DefinitionVersionId, nameof(value.DefinitionVersionId));
        ArgumentException.ThrowIfNullOrWhiteSpace(value.ArtifactVersion);
        if (value.SourceVersion is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(value.SourceVersion);
        if (!Enum.IsDefined(value.Scope))
            throw new ArgumentOutOfRangeException(nameof(value.Scope));
        if (value.PublicationScope is not null && (value.Scope != WorkflowExecutableReferenceScope.Published || value.PublishedAt is null || value.ActivationId is null ||
            value.SlotId is null || value.SourceReferenceId != WorkflowActivationReferenceIdentity.Create(value.ActivationId) ||
            !value.SlotId.StartsWith($"activation-slot:{value.DefinitionId.Length.ToString(CultureInfo.InvariantCulture)}:{value.DefinitionId}:", StringComparison.Ordinal)))
            throw new ArgumentException("Scoped publication requires its exact logical activation source provenance.", nameof(value));
    }

    private static void ValidateBound(string value, string parameterName)
    {
        if (value.Length > RuntimeArtifactEfModule.IdentityMaximumLength)
            throw new ArgumentOutOfRangeException(parameterName);
    }

    private static string SerializeEnvelope(WorkflowExecutableSourceReference value)
    {
        using var reference = JsonDocument.Parse(RuntimeArtifactJson.Serialize(value));
        var json = JsonSerializer.Serialize(new { collection = "workflowExecutableSourceReference", artifactId = Encode(value.ArtifactId), reference = reference.RootElement }, Elsa.Serialization.Core.JsonBaseline.Options);
        using var validated = JsonDocument.Parse(json); // Validate the wrapper depth before it can become a persisted unreadable row.
        return json;
    }

    private static string ReadString(JsonElement node, string property) =>
        node.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } text &&
        !string.IsNullOrWhiteSpace(text)
            ? text
            : throw new InvalidDataException($"The source-reference envelope is missing '{property}'.");
    private static string CreateId(string scope, string value) => Hash($"{scope.Length}:{scope}{value.Length}:{value}");
    private static string NewIncarnationId() => Guid.NewGuid().ToString("N");
    private static string Hash(string value) => EfRelationalIdentity.Hash(value);
    private static string Encode(string value) => EfRelationalIdentity.Encode(value);
    private static string Decode(string value) => EfRelationalIdentity.Decode(value);
    private static string OrderKey(string value) => Convert.ToHexString(EfRelationalIdentity.CreateOrderKey(value, RuntimeArtifactEfModule.IdentityMaximumLength));

    // Scope values are opaque persistence partitions and are not subject to the artifact-id bound. The
    // trailing zero code unit makes the variable-length key preserve ordinal prefix ordering ("a" < "aa")
    // while the hexadecimal representation remains provider/collation stable.
    private static string ScopeOrderKey(string value)
    {
        var bytes = new byte[checked((value.Length + 1) * sizeof(char))];
        for (var index = 0; index < value.Length; index++)
        {
            bytes[index * sizeof(char)] = (byte)(value[index] >> 8);
            bytes[index * sizeof(char) + 1] = (byte)value[index];
        }

        return Convert.ToHexString(bytes);
    }

    private static RuntimeArtifactEntityFrameworkPersistenceException NormalizeProviderFailure(string operation, string identity, Exception inner) =>
        new(operation, identity, $"The EF runtime artifact store failed while {operation} workflow executable source reference '{identity}'.", inner);
    private string BuildBinding(Route route, string? scope, string? artifact, string? definition, WorkflowExecutableSourceReferencePageQuery? all, PersistenceAccessContext accessContext)
    {
        var shape = RuntimeArtifactJson.Serialize(new
        {
            Route = route.ToString(),
            Scope = scope is null ? null : Hash(scope),
            AccessPolicy = accessContext.AccessPolicy.ToString(),
            AcrossScopes = accessContext.AcrossScopes,
            Purpose = accessContext.Purpose?.Value,
            Artifact = artifact,
            Definition = definition,
            FilterScope = all?.Scope?.ToString(),
            FilterDefinition = all?.DefinitionId,
            all?.LiveOnly,
            NowTicks = all?.Now?.UtcTicks
        });
        return Hash(shape);
    }

    private string EncodeCursor(string binding, string scopeKey, string key, string id) => continuationCodec.EncodeJson(ContinuationPurpose, Encoding.UTF8.GetBytes(RuntimeArtifactJson.Serialize(new Cursor(1, binding, scopeKey, key, id))));

    private Cursor? Decode(string? token, string binding)
    {
        if (token is null)
            return null;
        try
        {
            var cursor = RuntimeArtifactJson.Deserialize<Cursor>(Encoding.UTF8.GetString(continuationCodec.DecodeJson(ContinuationPurpose, token)));
            if (cursor.Version != 1 || cursor.Binding != binding || string.IsNullOrWhiteSpace(cursor.ScopeKeyOrderKey) || string.IsNullOrWhiteSpace(cursor.Key) || string.IsNullOrWhiteSpace(cursor.Id))
                throw new FormatException();
            return cursor;
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or JsonException or InvalidOperationException or OverflowException)
        { throw new ArgumentException("The source-reference continuation token is invalid.", nameof(token), exception); }
    }

    private enum Route { All, Artifact, DefinitionVersion }
    private sealed record Cursor(int Version, string Binding, string ScopeKeyOrderKey, string Key, string Id);
}
