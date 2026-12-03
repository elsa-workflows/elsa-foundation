using System.Data;
using System.Data.Common;
using System.Text;
using Elsa.Persistence.EntityFramework;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores.EfRuntimeOperationalStoreSupport;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

internal sealed partial class EfRuntimeKernelExecutablePinStore(RuntimeDbContext context, IPersistenceAccessContextAccessor access,
    IWorkflowExecutableStore executables, IWorkflowExecutableRootWriteLeaseManager leases, TimeProvider clock,
    IWorkflowExecutableSourceReferenceStore? sourceReferences = null, EfWorkflowExecutableStore.LockedRootMaterialProof? rootProof = null)
    : IRuntimeKernelExecutablePinStore, IRuntimeKernelExecutablePinScanStore, IRuntimeMaterialRetentionRootSource,
        IAtomicPublishedExecutablePins
{
    private static readonly UTF8Encoding PinEncoding = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly EfWriteRetry Writes = new(EfWriteRetry.DefaultMaxAttempts, error =>
        EfRelationalExceptionClassifier.IsTransientWriteConflict(error) ||
        EfRelationalExceptionClassifier.IsSaveConflict(error, EfWriteConflict.Concurrency | EfWriteConflict.UniqueKey));

    public ValueTask<bool> TryPinAsync(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, CancellationToken cancellationToken = default) =>
        TryPinAsync(pins, null, null, cancellationToken);

    public ValueTask<bool> TryPinPublishedAsync(RuntimeKernelExecutablePin pin, WorkflowActivationSlot slot,
        WorkflowExecutableSourceReference source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pin);
        return TryPinPublicationAsync([pin], slot, source, cancellationToken);
    }

    string? IAtomicPublishedExecutablePins.PostgresConnectionString =>
        context.Database.ProviderName == EfProviderNames.PostgreSql ? context.Database.GetConnectionString() : null;

    bool IAtomicPublishedExecutablePins.CanShareTransaction(string connectionString) =>
        context.Database.ProviderName == EfProviderNames.PostgreSql &&
        string.Equals(context.Database.GetConnectionString(), connectionString, StringComparison.Ordinal);

    bool IAtomicPublishedExecutablePins.HasPhysicalPublicationAuthority(IWorkflowActivationAuthority slots, IWorkflowExecutableSourceReferenceStore sources) =>
        slots is EfWorkflowActivationAuthority authority && ReferenceEquals(authority.Context, context) &&
        sources is EfWorkflowExecutableSourceReferenceStore physical && ReferenceEquals(physical, sourceReferences) &&
        ReferenceEquals(physical.Context, context);

    ValueTask<bool> IAtomicPublishedExecutablePins.TryPinAndAdmitAsync(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, WorkflowActivationSlot slot,
        WorkflowExecutableSourceReference source, Func<DbTransaction, CancellationToken, ValueTask<bool>> admit, Func<bool>? canCommit,
        CancellationToken budget, CancellationToken caller) =>
        PinObservedAndAdmitAsync(pins, slot, source, admit, canCommit, budget, caller);

    ValueTask<bool> IAtomicPublishedExecutablePins.TryPinAndAdmitAsync(IReadOnlyCollection<RuntimeKernelExecutablePin> pins,
        AtomicPublishedExecutableAuthority authority, Func<DbTransaction, CancellationToken, ValueTask<bool>> admit, Func<bool>? canCommit,
        CancellationToken budget, CancellationToken caller) =>
        PinLockedAndAdmitAsync(pins, authority.DefinitionId, authority.SlotName, authority.SourceReferenceId, authority.Matches,
            admit, canCommit, budget, caller);

    // The two forms behind the Runtime-internal contract. Their parameter types are public, so the provider checks can call them.
    internal ValueTask<bool> PinObservedAndAdmitAsync(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, WorkflowActivationSlot slot,
        WorkflowExecutableSourceReference source, Func<DbTransaction, CancellationToken, ValueTask<bool>> admit, Func<bool>? canCommit,
        CancellationToken budget, CancellationToken caller) =>
        TryPinPublicationAsync(pins, slot, source, budget, new(admit, canCommit, caller));

    internal ValueTask<bool> PinLockedAndAdmitAsync(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, string definitionId,
        string slotName, string sourceReferenceId, Func<WorkflowActivationSlot, WorkflowExecutableSourceReference, bool> matches,
        Func<DbTransaction, CancellationToken, ValueTask<bool>> admit, Func<bool>? canCommit, CancellationToken budget, CancellationToken caller) =>
        TryPinAsync(pins, null, null, budget, new(admit, canCommit, caller, new(definitionId, slotName, sourceReferenceId, matches)));

    private sealed record SharedAdmission(Func<DbTransaction, CancellationToken, ValueTask<bool>> Write, Func<bool>? CanCommit,
        CancellationToken Caller, AtomicPublishedExecutableAuthority? Authority = null);

    private ValueTask<bool> TryPinPublicationAsync(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, WorkflowActivationSlot slot,
        WorkflowExecutableSourceReference source, CancellationToken cancellationToken, SharedAdmission? shared = null)
    {
        ArgumentNullException.ThrowIfNull(pins);
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(source);
        if (!MatchesPublication(pins, slot, source))
            throw new ArgumentException("The selected source and slot must belong to every published executable pin.", nameof(source));
        return TryPinAsync(pins, new(slot, source, RequirePhysicalSourceStore()), null, cancellationToken, shared);
    }

    private EfWorkflowExecutableSourceReferenceStore RequirePhysicalSourceStore() =>
        sourceReferences is EfWorkflowExecutableSourceReferenceStore physical && ReferenceEquals(physical.Context, context)
            ? physical : throw new NotSupportedException("Published executable pins require the physical Runtime source reference store.");

    private static bool MatchesPublication(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, WorkflowActivationSlot slot,
        WorkflowExecutableSourceReference source) =>
        source.ActivationId is { } activation && slot.ActiveActivationId == activation && slot.SlotId == source.SlotId &&
        source.SourceReferenceId == WorkflowActivationReferenceIdentity.Create(activation) && slot.WorkflowDefinitionId == source.DefinitionId &&
        source.Scope == WorkflowExecutableReferenceScope.Published && pins.All(pin => pin is not null &&
            source.ArtifactId == pin.Executable.ArtifactId && (source.TenantId ?? PersistenceScope.DefaultValue) == pin.Tenant &&
            (source.PublicationScope is null || source.PublicationScope == pin.Scope));

    public ValueTask<bool> TryPinTestRunAsync(RuntimeKernelExecutablePin pin, WorkflowTestScope scope,
        WorkflowExecutableSourceReference source, WorkflowTestRunActorBinding? observedBinding, CancellationToken cancellationToken = default) =>
        PinTestRunAsync(pin, scope, source, observedBinding, attached: false, cancellationToken);

    public ValueTask<bool> TryPinAttachedTestRunAsync(RuntimeKernelExecutablePin pin, WorkflowTestScope scope,
        WorkflowExecutableSourceReference source, WorkflowTestRunActorBinding root, CancellationToken cancellationToken = default) =>
        PinTestRunAsync(pin, scope, source, root, attached: true, cancellationToken);

    private ValueTask<bool> PinTestRunAsync(RuntimeKernelExecutablePin pin, WorkflowTestScope scope,
        WorkflowExecutableSourceReference source, WorkflowTestRunActorBinding? observedBinding, bool attached, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pin);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(source);
        if (pin.IsolatedTenant is null || pin.IsolatedTenant == pin.Tenant || source.SourceReferenceId != scope.ScopeId ||
            source.Scope != WorkflowExecutableReferenceScope.TestRun ||
            (attached ? observedBinding is null || observedBinding.ActorReference == pin.ActorReference : source.ArtifactId != pin.Executable.ArtifactId) ||
            source.TenantId != scope.TenantId || (scope.TenantId ?? PersistenceScope.DefaultValue) != pin.Tenant ||
            source.ExpiresAt != scope.ExpiresAt)
            throw new ArgumentException("The selected source and scope must belong to this isolated Test Run executable pin.", nameof(source));
        if (sourceReferences is not EfWorkflowExecutableSourceReferenceStore physical || !ReferenceEquals(physical.Context, context))
            throw new NotSupportedException("Test Run executable pins require the physical Runtime source reference store.");
        return TryPinAsync([pin], null, new(scope, source, physical, observedBinding, attached), cancellationToken);
    }

    private sealed record PublishedPin(WorkflowActivationSlot Slot, WorkflowExecutableSourceReference Source, EfWorkflowExecutableSourceReferenceStore Physical);
    private sealed record TestPin(WorkflowTestScope Scope, WorkflowExecutableSourceReference Source,
        EfWorkflowExecutableSourceReferenceStore Physical, WorkflowTestRunActorBinding? ObservedBinding, bool Attached);

    private async ValueTask<bool> TryPinAsync(IReadOnlyCollection<RuntimeKernelExecutablePin> pins, PublishedPin? published, TestPin? test,
        CancellationToken cancellationToken, SharedAdmission? shared = null)
    {
        ArgumentNullException.ThrowIfNull(pins);
        RuntimeStorePageRequest.ValidateLimit(pins.Count, nameof(pins));
        var scope = Bind();
        var desired = new Dictionary<string, RuntimeKernelExecutablePin>(StringComparer.Ordinal);
        foreach (var pin in pins)
        {
            Validate(pin, scope);
            if (test is null && pin.IsolatedTenant is not null)
                throw new ArgumentException("An isolated executable pin requires an exact Test Run authority.", nameof(pins));
            if (!desired.TryAdd(Identity(pin), pin)) throw new ArgumentException("An actor birth can be pinned only once in a batch.", nameof(pins));
        }

        if (executables.GetMaterialStore() is not EfWorkflowExecutableStore material || !ReferenceEquals(material.Context, context) ||
            context.Database.CurrentTransaction is not null || context.ChangeTracker.HasChanges())
            throw new NotSupportedException("Kernel executable pins require one clean Runtime transaction over the selected material store.");

        return await Writes.RunAsync(context, TryWriteAsync,
            error =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException("The Runtime executable pin batch exceeded its write retry budget.", error);
            }, cancellationToken);

        async ValueTask<bool> TryWriteAsync()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ProtectedArtifact() is { } artifact && await TryProtectedAsync(artifact) is { } covered) return covered;
            // An unshared pin keeps its first read outside the reconciliation below: a read that fails there
            // goes to the retry policy as it is, with no second read.
            var first = shared is null ? await ReadBatchAsync(desired, cancellationToken) : default;
            try
            {
                if (shared is not null && await TrySharedMaterialLockAsync() is { } sharedResult) return sharedResult;
                var initial = shared is null ? first : await ReadBatchAsync(desired, cancellationToken);
                if (initial.Released) return false;
                if (initial.Missing.Count == 0 && test is null) return true;
                var accepted = false;
                // Acquire all immutable material dependencies before starting the Runtime transaction. Foundation
                // can commit the actor birth only after this transaction makes the pins visible to Runtime GC.
                await leases.ExecuteFencedAsync(Roots(initial.Missing),
                    $"kernel-executable-pin:{Guid.NewGuid():N}", async (grants, token) =>
                    {
                        await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                        try
                        {
                            var current = await ReadBatchAsync(desired, token);
                            if (current.Released) return;
                            if (current.Missing.Count == 0 && test is null)
                            {
                                accepted = true;
                                return;
                            }
                            var roots = Roots(current.Missing);
                            var deadlines = await material.FenceRootWriteLeasesAsync(grants, clock, token, expectedRoots: roots);
                            accepted = await StageAndCommitAsync(transaction, current.Missing, deadlines, false, token);
                        }
                        finally { context.ChangeTracker.Clear(); }
                    }, cancellationToken);
                return accepted;
            }
            catch (OperationCanceledException) when ((shared?.Caller ?? cancellationToken).IsCancellationRequested) { throw; }
            catch
            {
                // Reconcile an identical concurrent insert or a commit whose acknowledgement was lost.
                var current = await ReadBatchAsync(desired, shared?.Caller ?? cancellationToken);
                if (current.Released) return false;
                if (test is not null || current.Missing.Count != 0) throw;
                return true;
            }
        }

        async ValueTask<bool?> TrySharedMaterialLockAsync()
        {
            // Every accepting authority is an existing row locked through commit. A missing row refuses or
            // falls back, so no successful admission relies on protecting an absent row or predicate here.
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
            try
            {
                var current = await ReadBatchAsync(desired, cancellationToken);
                if (current.Released) return false;
                // The pins exist, so an earlier attempt committed them together with its write. The publication may
                // have been replaced since. That does not undo the admission, and the caller's write is not asked again.
                if (current.Missing.Count == 0) return true;
                if (Roots(current.Missing) is not [var root] ||
                    !await material.TryShareLockDependencyFreeRootAsync(root, rootProof, cancellationToken)) return null;
                return await StageAndCommitAsync(transaction, current.Missing, [], true, cancellationToken);
            }
            finally { context.ChangeTracker.Clear(); }
        }

        async ValueTask<WorkflowExecutableSourceReference?> ReadAtomicSourceAsync(AtomicPublishedExecutableAuthority target, CancellationToken token)
        {
            var slot = await EfAdmissionTargetFence.ReadLockedSlotAsync(context, scope.Value, target.DefinitionId, target.SlotName, token);
            if (slot is null || await RequirePhysicalSourceStore().ReadPhysicalMaintenanceSourceAsync(scope.Value, target.SourceReferenceId,
                token, shareLock: true) is not { Value: var source } ||
                !MatchesPublication(pins, slot, source) || !target.Matches(slot, source) || !source.IsLive(clock.GetUtcNow()))
                return null;
            return source;
        }

        async ValueTask<bool> StageAndCommitAsync(IDbContextTransaction transaction, IReadOnlyCollection<RuntimeKernelExecutablePin> missing,
            IReadOnlyList<(WorkflowExecutableRootWriteLease Grant, DateTimeOffset ExpiresAt)> deadlines, bool shareLock, CancellationToken token)
        {
            if (published is { } authority && (!await EfAdmissionTargetFence.LockSlotAsync(context, scope.Value,
                authority.Slot.WorkflowDefinitionId, authority.Slot.SlotName, authority.Slot, token, shareLock) ||
                !await EfAdmissionTargetFence.LockSourceAsync(authority.Physical, scope.Value, authority.Source, token, shareLock) ||
                !authority.Source.IsLive(clock.GetUtcNow()))) return false;
            if (test is { } selected && (!await EfAdmissionTargetFence.LockSourceAsync(selected.Physical, scope.Value,
                selected.Source, token) || !await StageTestScopeAsync(selected, scope.Value, pins.Single(), token))) return false;

            WorkflowExecutableSourceReference? lockedSource = null;
            if (shared?.Authority is { } target && (lockedSource = await ReadAtomicSourceAsync(target, token)) is null)
                return false;

            // Stage Foundation admission while publication and material authority stays locked.
            // Allocate retention ordinals just before commit, once creator or checkpoint writes have landed
            // in this transaction. Both admission paths acquire the Foundation locks before the ordinal.
            if (shared is { } admission && !await WriteAdmissionAsync(transaction, admission, token)) return false;
            var pending = missing.Select(Create).OrderBy(row => row.Id, StringComparer.Ordinal).ToArray();
            if (pending.Length > 0)
            {
                var written = shared is not null && shareLock
                    ? await TryInsertSharedPinsAsync(scope, pending, token)
                    : null;
                if (written is { } count)
                {
                    if (count != pending.Length) return false;
                }
                else
                {
                    await AssignOrdinalsAsync(scope, pending, token, lockAllocation: shareLock);
                    context.KernelExecutablePins.AddRange(pending);
                }
            }
            await context.SaveChangesAsync(token);
            foreach (var (grant, expires) in deadlines)
                if (clock.GetUtcNow() >= expires)
                    throw new WorkflowExecutableRootWriteLeaseLostException(grant.ArtifactId, grant.LeaseId);
            if ((lockedSource ?? published?.Source ?? test?.Source) is { } committedSource && !committedSource.IsLive(clock.GetUtcNow()))
                return false;
            if (shared?.CanCommit?.Invoke() == false) return false;
            token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(shared?.Caller ?? token);
            return true;
        }

        async ValueTask<bool> WriteAdmissionAsync(IDbContextTransaction transaction, SharedAdmission admission, CancellationToken token)
        {
            var path = await context.Database.SqlQueryRaw<string>("""SELECT pg_catalog.current_setting('search_path') AS "Value" """)
                .SingleAsync(token);
            if (!await admission.Write(transaction.GetDbTransaction(), token)) return false;
            // The borrowed Actor DbContext pins its own namespace with SET LOCAL. Restore the original
            // Runtime path before resolving any Runtime row, also when the modules use different schemas.
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""SELECT pg_catalog.set_config('search_path', {path}, true)""", token);
            return true;
        }

        // The artifact of a root start of a published activation, the starts the activation's protection row covers
        // (#6350); null for every other pin, which stays a per-start pin.
        string? ProtectedArtifact() =>
            test is null && (published is not null || shared?.Authority is not null) &&
            desired.Values.Select(pin => pin.Executable.ArtifactId).Distinct(StringComparer.Ordinal).ToArray() is [var artifact]
                ? artifact : null;

        // A root start of a published activation whose protection row is open writes no pin: the row roots the
        // material until a release proves no run needs it. The start still locks the exact slot and live source, then
        // the row. A switch that updates the row before the slot can deadlock with it on PostgreSQL; either side is
        // retried, and the start then sees the moved slot. Held starts commit their birth after this transaction, as
        // they did after their pin: the release's grace after supersession outlasts their budget.
        // Null when the row is not open (a slot activated before protection rows existed): the start pins as before,
        // and the next activation opens the row.
        // A slot or source that no longer matches also answers null: the pin path then reconciles a start whose pins an
        // earlier attempt committed, or refuses it, as it always did.
        async ValueTask<bool?> TryProtectedAsync(string artifact)
        {
            var postgres = context.Database.ProviderName == EfProviderNames.PostgreSql;
            await using var transaction = await context.Database.BeginTransactionAsync(
                postgres ? IsolationLevel.ReadCommitted : IsolationLevel.Serializable, cancellationToken);
            try
            {
                WorkflowExecutableSourceReference source;
                if (shared?.Authority is { } target)
                {
                    if (await ReadAtomicSourceAsync(target, cancellationToken) is not { } locked) return null;
                    source = locked;
                }
                else
                {
                    var authority = published!;
                    if (!await EfAdmissionTargetFence.LockSlotAsync(context, scope.Value, authority.Slot.WorkflowDefinitionId,
                            authority.Slot.SlotName, authority.Slot, cancellationToken, postgres) ||
                        !await EfAdmissionTargetFence.LockSourceAsync(authority.Physical, scope.Value, authority.Source, cancellationToken, postgres) ||
                        !authority.Source.IsLive(clock.GetUtcNow()))
                        return null;
                    source = authority.Source;
                }
                if (!await EfRuntimeKernelExecutableProtections.IsOpenAsync(context, scope.Value, artifact, postgres, cancellationToken))
                    return null;
                if (shared is { } admission && !await WriteAdmissionAsync(transaction, admission, cancellationToken)) return false;
                if (!source.IsLive(clock.GetUtcNow()) || shared?.CanCommit?.Invoke() == false) return false;
                cancellationToken.ThrowIfCancellationRequested();
                await transaction.CommitAsync(shared?.Caller ?? cancellationToken);
                return true;
            }
            finally { context.ChangeTracker.Clear(); }
        }

        WorkflowExecutableIdentity[] Roots(IEnumerable<RuntimeKernelExecutablePin> missing) =>
            (test is null ? missing : desired.Values).Select(pin => pin.Executable).Distinct().ToArray();
    }

    private async ValueTask<bool> StageTestScopeAsync(TestPin expected, string scope, RuntimeKernelExecutablePin pin,
        CancellationToken token)
    {
        try
        {
            var (row, record) = await EfRuntimeCheckpointTestScopeParticipantStaging.RequireOpenAsync(context, expected.Scope,
                clock.GetUtcNow(), scope, token);
            if (record.InlineStart is not (null or WorkflowTestRunInlineState.Pending)) return false;
            if (expected.Attached)
            {
                if (record.IsolatedActor != expected.ObservedBinding) return false;
                row.Revision = checked(row.Revision + 1);
                return true;
            }
            var selected = new WorkflowTestRunActorBinding(pin.ActorReference, pin.Issuance);
            if (record.IsolatedActor != selected && record.IsolatedActor != expected.ObservedBinding) return false;
            WorkflowTestScopeEfSupport.Copy(row, record with { IsolatedActor = selected }, checked(row.Revision + 1));
            return true;
        }
        catch (TestScopeAdmissionException)
        {
            return false;
        }
    }

    public async ValueTask<string?> ReadOpenTailAsync(PersistenceScope scope, CancellationToken cancellationToken = default) =>
        await OpenPins(context, Bind(scope)).OrderByDescending(row => row.Id).Select(row => row.Id).FirstOrDefaultAsync(cancellationToken);

    public async ValueTask<RuntimeKernelExecutablePinPage> ListOpenAsync(PersistenceScope scope, string? after, string through, int limit,
        CancellationToken cancellationToken = default)
    {
        Bind(scope);
        RuntimeStorePageRequest.ValidateLimit(limit, nameof(limit));
        RequireCursor(through, nameof(through));
        if (after is not null) RequireCursor(after, nameof(after));
        var query = OpenPins(context, scope).Where(row => string.Compare(row.Id, through) <= 0);
        if (after is not null) query = query.Where(row => string.Compare(row.Id, after) > 0);
        var rows = await query.OrderBy(row => row.Id).Take(limit + 1).ToArrayAsync(cancellationToken);
        return new(rows.Take(limit).Select(row => ReadOpen(row, scope)).ToArray(), rows.Length > limit ? rows[limit - 1].Id : null);
    }

    bool IRuntimeMaterialRetentionRootSource.IsCoveredBy(IWorkflowExecutableStore material) =>
        material is EfWorkflowExecutableStore physical && ReferenceEquals(physical.Context, context);

    public ValueTask<IReadOnlyCollection<string>> ListPinnedExecutableArtifactIdsAsync(CancellationToken cancellationToken = default) =>
        ReadPinnedExecutableIdsAsync(context, Bind(), cancellationToken);

    internal static async ValueTask<IReadOnlyCollection<string>> ReadPinnedExecutableIdsAsync(RuntimeDbContext context,
        PersistenceScope scope, CancellationToken cancellationToken)
    {
        var roots = new HashSet<string>(StringComparer.Ordinal);
        var scopeKey = Encode(scope.Value);
        var scopeHash = Hash(scope.Value);
        // Read a single rowset and check both scope-key fields when validating each result.
        var query = context.KernelExecutablePins.AsNoTracking().Where(row =>
            (row.ScopeKeyHash == scopeHash || row.ScopeKey == scopeKey) && row.ReleasedAtUtcTicks == null);
        await foreach (var row in query.AsAsyncEnumerable().WithCancellation(cancellationToken))
            roots.Add(ReadOpen(row, scope).Executable.ArtifactId);
        return roots;
    }

    public async ValueTask<bool> TryReleaseAsync(RuntimeKernelExecutablePin pin,
        Func<RuntimeKernelExecutablePin, CancellationToken, ValueTask<RuntimeKernelExecutablePinProof>> confirmAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(confirmAsync);
        var scope = Bind();
        Validate(pin, scope);
        if (context.Database.CurrentTransaction is not null || context.ChangeTracker.HasChanges())
            throw new NotSupportedException("Executable pin proof and release require a clean Runtime context.");
        var id = Identity(pin);
        var row = await FindAsync(id, cancellationToken);
        if (row is null) return false;
        if (CheckReplay(row, pin)) return true;

        RuntimeKernelExecutablePinProof proof;
        try { proof = await confirmAsync(pin, cancellationToken); }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
            (error is TimeoutException or DbException { IsTransient: true } || EfRelationalExceptionClassifier.IsTransientWriteConflict(error)))
        {
            return false;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (proof is not (RuntimeKernelExecutablePinProof.BirthRetired or RuntimeKernelExecutablePinProof.IssuanceFencedAbsent)) return false;

        var target = context.KernelExecutablePins.Where(item => item.Id == id && item.Revision == row.Revision &&
            item.ScopeKey == row.ScopeKey && item.ScopeKeyHash == row.ScopeKeyHash && item.Fingerprint == row.Fingerprint &&
            item.ArtifactId == row.ArtifactId && item.ContentJson == row.ContentJson && item.SchemaVersion == row.SchemaVersion && item.ReleasedAtUtcTicks == null);
        var schemaVersion = RuntimeSchemaWriteVersion.For(context, RuntimeKernelExecutablePinEfModule.SchemaFamily,
            RuntimeKernelExecutablePinEfModule.SchemaVersion, row.SchemaVersion);
        var now = clock.GetUtcNow().UtcTicks;
        if (await target.ExecuteUpdateAsync(update => update.SetProperty(item => item.ReleasedAtUtcTicks, now)
            .SetProperty(item => item.ArtifactId, (string?)null).SetProperty(item => item.ContentJson, (string?)null)
            .SetProperty(item => item.SchemaVersion, schemaVersion).SetProperty(item => item.Revision, 2), cancellationToken) == 1)
            return true;
        return await FindAsync(id, cancellationToken) is { } current && CheckReplay(current, pin);
    }

    private async ValueTask<(bool Released, List<RuntimeKernelExecutablePin> Missing)> ReadBatchAsync(
        Dictionary<string, RuntimeKernelExecutablePin> desired, CancellationToken token)
    {
        var ids = desired.Keys.ToArray();
        var rows = await context.KernelExecutablePins.AsNoTracking().Where(row => ids.Contains(row.Id)).ToDictionaryAsync(row => row.Id, token);
        var missing = new List<RuntimeKernelExecutablePin>();
        var released = false;
        foreach (var (id, pin) in desired)
        {
            if (rows.TryGetValue(id, out var row)) released |= CheckReplay(row, pin);
            else missing.Add(pin);
        }
        return (released, missing);
    }

    private static IQueryable<RuntimeKernelExecutablePinEntity> OpenPins(RuntimeDbContext context, PersistenceScope scope)
    {
        var scopeHash = Hash(scope.Value);
        return context.KernelExecutablePins.AsNoTracking().Where(row => row.ScopeKeyHash == scopeHash && row.ReleasedAtUtcTicks == null);
    }

    private Task<RuntimeKernelExecutablePinEntity?> FindAsync(string id, CancellationToken token) =>
        context.KernelExecutablePins.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, token);

    private RuntimeKernelExecutablePinEntity Create(RuntimeKernelExecutablePin pin) => new()
    {
        Id = Identity(pin), ScopeKey = Encode(pin.Scope.Value), ScopeKeyHash = Hash(pin.Scope.Value),
        Fingerprint = Fingerprint(pin), ArtifactId = Encode(pin.Executable.ArtifactId), ContentJson = RuntimeArtifactJson.Serialize(pin),
        SchemaVersion = RuntimeSchemaWriteVersion.For(context, RuntimeKernelExecutablePinEfModule.SchemaFamily,
            RuntimeKernelExecutablePinEfModule.SchemaVersion), Revision = 1
    };

    private static bool CheckReplay(RuntimeKernelExecutablePinEntity row, RuntimeKernelExecutablePin expected)
    {
        CheckEnvelope(row, expected.Scope);
        if (row.Id != Identity(expected) || row.Fingerprint != Fingerprint(expected))
            throw new InvalidDataException("The actor birth is already bound to a different executable pin or issuance.");
        if (row.ReleasedAtUtcTicks is null)
        {
            if (ReadOpen(row, expected.Scope) != expected) throw InvalidPin();
            return false;
        }
        if (row is not { Revision: 2, ReleasedAtUtcTicks: > 0, ArtifactId: null, ContentJson: null }) throw InvalidPin();
        return true;
    }

    private static RuntimeKernelExecutablePin ReadOpen(RuntimeKernelExecutablePinEntity row, PersistenceScope scope)
    {
        CheckEnvelope(row, scope);
        if (row is not { Revision: 1, ReleasedAtUtcTicks: null, ContentJson: { } json, ArtifactId: { } artifactId }) throw InvalidPin();
        var pin = RuntimeArtifactJson.Deserialize<RuntimeKernelExecutablePin>(json);
        Validate(pin, scope);
        if (row.Id != Identity(pin) || row.Fingerprint != Fingerprint(pin) || artifactId != Encode(pin.Executable.ArtifactId)) throw InvalidPin();
        return pin;
    }

    private static void CheckEnvelope(RuntimeKernelExecutablePinEntity row, PersistenceScope scope)
    {
        if (row.ScopeKey != Encode(scope.Value) || row.ScopeKeyHash != Hash(scope.Value) ||
            EfSchemaVersion.NotReadable(RuntimeKernelExecutablePinEfModule.Chain, row.SchemaVersion)) throw InvalidPin();
    }

    private PersistenceScope Bind(PersistenceScope? expected = null)
    {
        var scope = access.Current.RequireScope();
        if (!context.Database.IsRelational() || expected is not null && expected != scope)
            throw new InvalidOperationException("Executable pins require the selected ordinary Runtime persistence scope.");
        return scope;
    }

    private static void Validate(RuntimeKernelExecutablePin pin, PersistenceScope scope)
    {
        ArgumentNullException.ThrowIfNull(pin);
        ArgumentNullException.ThrowIfNull(pin.Executable);
        if (pin.Scope != scope || pin.Tenant != scope.Value)
            throw new InvalidOperationException("The actor tenant differs from the selected Runtime persistence scope.");
        Text(pin.Tenant, 4_096, nameof(pin.Tenant));
        if (pin.IsolatedTenant is { } isolated) Text(isolated, 64, nameof(pin.IsolatedTenant));
        Text(pin.ActorReference, 256, nameof(pin.ActorReference));
        Text(pin.Issuance, 4_096, nameof(pin.Issuance));
        foreach (var identity in new[] { pin.Executable.ArtifactId, pin.Executable.ArtifactHash, pin.Executable.ArtifactVersion,
                     pin.Executable.DefinitionId, pin.Executable.DefinitionVersionId })
            Text(identity, 4_096, nameof(pin.Executable));
    }

    private static void Text(string value, int maxBytes, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameter);
        if (PinEncoding.GetByteCount(value) > maxBytes || value.Any(char.IsControl))
            throw new ArgumentException("Executable pin fields must fit their bound and contain no control characters.", parameter);
    }

    private static void RequireCursor(string cursor, string parameter)
    {
        ArgumentNullException.ThrowIfNull(cursor, parameter);
        if (cursor.Length != 64 || cursor.AsSpan().IndexOfAnyExcept("0123456789ABCDEF") >= 0)
            throw new ArgumentException("Invalid executable pin cursor.", parameter);
    }

    private static string Identity(RuntimeKernelExecutablePin pin) => CompositeId(pin.Scope.Value, "kernel-executable-pin", pin.ActorReference);
    private static string Fingerprint(RuntimeKernelExecutablePin pin) => Hash(RuntimeArtifactJson.Serialize(pin));
    private static InvalidDataException InvalidPin() => new("The stored executable pin differs from its authoritative row envelope.");
}
